using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

/// <summary>One hit landing on a colony: the hit in the strike-site frame (see <see cref="ColonyStrikeSite"/>, its entry is
/// set by <see cref="ColonyStrikeSite.Aim"/>), the installation it lands on (null: open ground) and how far east of the middle
/// of the installation's column in the colony's side cut.</summary>
public sealed record GroundImpact(DamageEvent Hit, string? SlotId, double LateralM);

/// <summary>What a strike on a colony did.</summary>
/// <param name="Replays">The replay of the strike's one resolve on the colony's side cut (none when no installation was struck), -1 when none was captured.</param>
public sealed record ColonyStrikeOutcome(int Impacts, int OpenGroundImpacts, int InstallationsDamaged, int InstallationsDestroyed, long Casualties,
    IReadOnlyList<long> Replays);

/// <summary>
/// Space-to-ground combat (docs/plans/space-to-ground-combat.md): the rules for a ship striking a colony on the body it
/// orbits, the geometry of the strike, which installation each hit lands on, the casualties, and resolving the hits
/// against the colony's <see cref="ColonyStrikeSite"/> (its whole side cut) through <see cref="DamageService.ResolveBody"/>.
/// <para>Geometry: a strike is resolved as if from directly overhead at the ship's altitude. A ship orbits far faster than
/// a siege lasts, so it is taken to fire as the colony passes under it; the line through the planet is not checked.</para>
/// </summary>
public static class GroundStrike
{
    /// <summary>A ship may strike the surface from up to this many body radii above it...</summary>
    public const double MaxStrikeAltitudeRadii = 0.25;
    /// <summary>...or this high, whichever is more (small moons), metres.</summary>
    public const double MinMaxStrikeAltitudeM = 500_000;

    /// <summary>People per square metre of a settlement's open ground (2,000 per km²).</summary>
    public const double UrbanDensityPerM2 = 0.002;
    /// <summary>Radius within which an impact kills, metres per cube root of its TNT-equivalent kilograms.</summary>
    public const double LethalRadiusMPerCubeRootKg = 3.0;
    public const double TntJPerKg = 4.184e6;
    /// <summary>Share of a beam's energy an atmosphere of 1 atm takes out on the way down: exp(-this × pressure).</summary>
    public const double BeamExtinctionPerAtm = 0.3;

    /// <summary>A strike with more energy than this goes to the simple engine (SandSim hits its watchdog on megaton hits).</summary>
    public const double MaxEngineEnergyJ = 1e10;

    /// <summary>A missile aimed at a colony fuzes when it is this close to it: it has reached the ground.</summary>
    public const double MissileFuzeRadiusM = 100;

    /// <summary>A colony struck in the last <see cref="BombardedFor"/> takes <see cref="BombardedSatisfaction"/> on its satisfaction.</summary>
    public static readonly TimeSpan BombardedFor = TimeSpan.FromDays(30);
    public const double BombardedSatisfaction = -20;

    public static bool IsGroundTarget(Entity? entity) => entity != null && entity.HasDataBlob<ColonyInfoDB>();

    public static Entity? BodyOf(Entity colony)
        => colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : null;

    public static double MaxStrikeAltitudeM(Entity body)
        => Math.Max(MinMaxStrikeAltitudeM, MaxStrikeAltitudeRadii * (body.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0));

    /// <summary>
    /// True when <paramref name="shooter"/> orbits the body <paramref name="colony"/> is on (is a position child of it): it
    /// can see the colony to target it, whatever its sensors hold. Striking also needs <see cref="TryGetGeometry"/>.
    /// </summary>
    public static bool OrbitsBodyOf(Entity shooter, Entity colony)
    {
        var body = BodyOf(colony);
        return body != null && shooter.IsValid && !IsGroundTarget(shooter) && shooter.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent == body;
    }

    /// <summary>A strike from orbit: the shooter's altitude, the colony's up, the shooter's velocity relative to the body, and the body.</summary>
    public readonly record struct StrikeGeometry(double AltitudeM, Vector3 Up, Vector3 ShooterVelocity, double Mu, double BodyRadiusM, Entity Body);

    /// <summary>
    /// True when <paramref name="shooter"/> can strike <paramref name="colony"/> from where it is: it is not a colony itself,
    /// it orbits (is a position child of) the colony's body, above the surface and no higher than <see cref="MaxStrikeAltitudeM"/>.
    /// </summary>
    public static bool TryGetGeometry(Entity shooter, Entity colony, out StrikeGeometry geometry)
    {
        geometry = default;
        var body = BodyOf(colony);
        // A colony on the same body is on the ground, not in orbit over it.
        if (body == null || !body.IsValid || !shooter.IsValid || IsGroundTarget(shooter) || !shooter.TryGetDataBlob<PositionDB>(out var pos) || pos.Parent != body
            || !body.TryGetDataBlob<MassVolumeDB>(out var mv) || !colony.TryGetDataBlob<PositionDB>(out var colonyPos))
            return false;
        var bodyPos = body.GetDataBlob<PositionDB>().AbsolutePosition;
        var rel = pos.AbsolutePosition - bodyPos;
        double altitude = rel.Length() - mv.RadiusInM;
        if (!(altitude >= 0) || altitude > MaxStrikeAltitudeM(body))
            return false;
        var colonyRel = colonyPos.AbsolutePosition - bodyPos;
        var up = colonyRel.Length() > 0 ? colonyRel / colonyRel.Length() : rel / rel.Length();
        Vector3 velocity;
        try
        {
            var now = shooter.StarSysDateTime;
            velocity = MoveMath.GetAbsoluteFutureVelocity(shooter, now) - MoveMath.GetAbsoluteFutureVelocity(body, now);
        }
        catch (Exception)
        {
            velocity = Vector3.Zero;
        }
        geometry = new StrikeGeometry(altitude, up, velocity, GeneralMath.StandardGravitationalParameter(mv.MassDry), mv.RadiusInM, body);
        return true;
    }

    /// <summary>
    /// A slug fired straight down at <paramref name="muzzleMs"/>: its speed down at the ground (muzzle plus the shooter's own
    /// sink, gaining the fall from the shooter's altitude) and along it (the shooter's orbital speed), m/s.
    /// </summary>
    public static (double DownMs, double AlongMs) ImpactSpeeds(StrikeGeometry g, double muzzleMs)
    {
        double vertical = Vector3.Dot(g.ShooterVelocity, g.Up);
        double start = Math.Max(0, muzzleMs) + Math.Max(0, -vertical);
        double r = g.BodyRadiusM + g.AltitudeM;
        double fall = g.BodyRadiusM > 0 ? 2 * g.Mu * (1 / g.BodyRadiusM - 1 / r) : 0;
        double down = Math.Sqrt(start * start + Math.Max(0, fall));
        double along = (g.ShooterVelocity - g.Up * vertical).Length();
        return (down, along);
    }

    /// <summary>Seconds a slug fired down at <paramref name="muzzleMs"/> takes to reach the ground (even acceleration).</summary>
    public static double TimeOfFlightS(StrikeGeometry g, double muzzleMs)
    {
        double vertical = Vector3.Dot(g.ShooterVelocity, g.Up);
        double start = Math.Max(0, muzzleMs) + Math.Max(0, -vertical);
        var (down, _) = ImpactSpeeds(g, muzzleMs);
        return start + down > 0 ? 2 * g.AltitudeM / (start + down) : double.PositiveInfinity;
    }

    /// <summary>Share of a beam's energy that gets through the body's atmosphere to the ground.</summary>
    public static double BeamTransmission(Entity body)
        => body.TryGetDataBlob<AtmosphereDB>(out var air) && air.Pressure > 0 ? Math.Exp(-BeamExtinctionPerAtm * air.Pressure) : 1;

    /// <summary>A kinetic round in the site frame: down is -Y, along is +X. Its entry is set by <see cref="ColonyStrikeSite.Aim"/>.</summary>
    public static KineticHit KineticRound(double massKg, double downMs, double alongMs, string? material, double radiusM, string? source)
    {
        var velocity = new Vec3d(alongMs, -Math.Abs(downMs), 0);
        return new KineticHit(new ImpactGeometry(ColonyStrikeSite.SliceId, Vec3d.Zero, velocity.Normalized()), massKg, velocity, material, radiusM, source);
    }

    /// <summary>A beam pulse straight down.</summary>
    public static BeamHit BeamPulse(double energyJ, double wavelengthNm, double spotRadiusM, string? source)
        => new(new ImpactGeometry(ColonyStrikeSite.SliceId, Vec3d.Zero, new Vec3d(0, -1, 0)), energyJ, 1, wavelengthNm, spotRadiusM, source);

    /// <summary>A blast <paramref name="heightM"/> above the roof (0 with <paramref name="contact"/>: on it).</summary>
    public static BlastHit Blast(double yieldJ, double heightM, bool contact, double padRadiusM, string? source)
        => new(new ImpactGeometry(ColonyStrikeSite.SliceId, Vec3d.Zero, new Vec3d(0, -1, 0)), yieldJ, contact ? 0 : Math.Max(0, heightM), source)
        {
            IsContact = contact,
            PadRadiusM = contact ? padRadiusM : 0,
        };

    /// <summary>The installations a strike can land on: every component of the colony with a slot, in slot order.</summary>
    public static List<ComponentInstance> Installations(Entity colony)
        => colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            ? instances.BySlot.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList()
            : new List<ComponentInstance>();

    /// <summary>
    /// The ground an installation offers a falling round, m²: the square of <see cref="ColonyStrikeSite.BuildingSize"/>,
    /// at most 16 x 16 m. Not the layout footprint the site is built on (see docs/plans/space-to-ground-combat.md, hit chance).
    /// </summary>
    static double FootprintM2(ComponentInstance installation)
    {
        var (w, _) = ColonyStrikeSite.BuildingSize(installation.Design.VolumePerUnit);
        return w * w;
    }

    /// <summary>Length of the installation's footprint along the ground, as the colony's layout and its side cut have it, metres.</summary>
    static double LengthM(Entity colony, ComponentInstance installation)
        => FacilityFootprints.Of(installation.Design, colony.Manager?.Game?.StartingGameData).LengthM;

    static long Population(Entity colony)
        => colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.Population.Values.Sum() : 0;

    /// <summary>The colony's ground: its buildings' footprints plus the open ground its people live on (at <see cref="UrbanDensityPerM2"/>), m².</summary>
    public static double SettlementAreaM2(Entity colony)
        => Installations(colony).Sum(FootprintM2) + Population(colony) / UrbanDensityPerM2;

    /// <summary>
    /// Where one hit lands: on the installation in <paramref name="aimSlot"/> with the chance a round spread by
    /// <paramref name="sigmaM"/> lands on its footprint; otherwise (or with no aim) anywhere on the colony's ground, an
    /// installation by its share of <see cref="SettlementAreaM2"/>, else open ground (null). The lateral offset is spread
    /// over the length of the installation's layout footprint, where it stands in the colony's side cut.
    /// </summary>
    public static (ComponentInstance? Installation, double LateralM) PickTarget(Entity colony, string? aimSlot, double sigmaM, Random rng)
    {
        var installations = Installations(colony);
        if (aimSlot != null)
        {
            var aimed = installations.FirstOrDefault(i => i.SlotId == aimSlot);
            if (aimed != null)
            {
                double area = FootprintM2(aimed);
                if (rng.NextDouble() < KineticBallistics.HitChance(sigmaM, Math.Sqrt(area / Math.PI)))
                    return (aimed, (rng.NextDouble() - 0.5) * LengthM(colony, aimed));
            }
        }
        double total = installations.Sum(FootprintM2) + Population(colony) / UrbanDensityPerM2;
        double x = rng.NextDouble() * total;
        foreach (var installation in installations)
        {
            double area = FootprintM2(installation);
            if (x < area)
                return (installation, (rng.NextDouble() - 0.5) * LengthM(colony, installation));
            x -= area;
        }
        return (null, 0);
    }

    /// <summary>Ground within which an impact of <paramref name="energyJ"/> kills, m² (blast scaling on its TNT equivalent).</summary>
    public static double LethalAreaM2(double energyJ)
    {
        double r = LethalRadiusMPerCubeRootKg * Math.Cbrt(Math.Max(0, energyJ) / TntJPerKg);
        return Math.PI * r * r;
    }

    /// <summary>
    /// Resolves <paramref name="impacts"/> on <paramref name="colony"/> and applies them: every hit on an installation in one
    /// batch on the colony's <see cref="ColonyStrikeSite"/> (its whole side cut; the simple engine above
    /// <see cref="MaxEngineEnergyJ"/>), each installation's health set and a destroyed one removed, neighbours included;
    /// casualties from every impact's energy; the colony's log, a <see cref="ColonyStrikeDB"/> and an event for both sides.
    /// </summary>
    public static ColonyStrikeOutcome Strike(Entity colony, IReadOnlyList<GroundImpact> impacts, Entity? attacker, string source, DateTime at, ulong seed)
    {
        if (!colony.IsValid || impacts.Count == 0 || !colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return new ColonyStrikeOutcome(0, 0, 0, 0, 0, Array.Empty<long>());
        var game = colony.Manager.Game;
        var rng = new Pcg32Random(seed);
        string headline = ShipCombatLog.HitHeadline(colony, attacker, source).Replace("Hit by ", "Struck from orbit by ");
        string colonyName = colony.GetOwnersName();
        bool capture = game.Damage.ShouldCaptureReplay(colony);

        // Casualties first, from the colony as it was: every impact kills on the ground round it, wherever it lands.
        double expected = impacts.Sum(i => LethalAreaM2(i.Hit.IncomingEnergyJ)) * UrbanDensityPerM2;
        long killed = (long)Math.Floor(expected);
        if (rng.NextDouble() < expected - killed)
            killed++;
        killed = Math.Min(killed, Population(colony));

        int damaged = 0, destroyed = 0;
        var replays = new List<long>();
        var onInstallations = impacts.Where(i => i.SlotId != null && instances.BySlot.ContainsKey(i.SlotId)).ToList();
        if (onInstallations.Count > 0)
        {
            var struck = onInstallations.Select(i => i.SlotId!).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var site = ColonyStrikeSite.Build(colony, struck);
            var events = onInstallations.Select(i => site.Aim(i.Hit, i.SlotId!, i.LateralM)).ToList();
            string? engineId = events.Sum(e => e.IncomingEnergyJ) > MaxEngineEnergyJ ? SimpleDamageEngine.EngineId : null;
            var before = instances.BySlot.ToDictionary(kv => kv.Key, kv => (kv.Value, kv.Value.HealthPercent), StringComparer.Ordinal);
            string names = string.Join(", ", struck.Select(site.SlotName).Distinct());
            // The Hit Replay gets the impact cinematic of the heaviest kinetic round on an installation (docs/plans/colony-impact.md §4.3).
            var main = onInstallations.Where(i => i.Hit is KineticHit).OrderByDescending(i => i.Hit.IncomingEnergyJ).FirstOrDefault();
            string title = $"{headline}: {names}";
            var outcome = game.Damage.ResolveBody(new BodyDamageRequest(site.Scene, site.Health, null, events,
                unchecked((ulong)rng.NextInt64()), at, colony.Id, colonyName, colony.FactionOwnerID, capture, title, site.SlotName, engineId)
            {
                DecorateReplay = main == null ? null
                    : record => record with { Cinematic = Pulsar4X.Colonies.Impact.ColonyImpact.StrikeCinematic(colony, (KineticHit)main.Hit, main.SlotId!, main.LateralM, record.Slots, title) },
            });
            // Only installations are kept: the ground's health is not.
            var own = outcome.Result with { Components = outcome.Result.Components.Where(c => instances.BySlot.ContainsKey(c.SlotId)).ToList() };
            var applied = DamageResultApplier.Apply(colony, own);
            damaged += applied.ComponentsDamaged;
            destroyed += applied.ComponentsDestroyed;
            replays.Add(outcome.ReplaySequence);

            // A line per installation struck or hurt: struck ones in slot order, then any neighbour the strike reached.
            var hurt = before.Where(kv => !struck.Contains(kv.Key) && (!instances.BySlot.ContainsKey(kv.Key) || kv.Value.Item1.HealthPercent < kv.Value.Item2))
                .Select(kv => kv.Key).OrderBy(s => s, StringComparer.Ordinal);
            foreach (string slot in struck.Concat(hurt))
            {
                var (installation, was) = before[slot];
                string what = !instances.BySlot.ContainsKey(slot) ? "destroyed"
                    : installation.HealthPercent < was ? $"health {was:P0} to {installation.HealthPercent:P0}"
                    : "no damage got through";
                int n = onInstallations.Count(i => i.SlotId == slot);
                string count = n == 0 ? "caught nearby" : n == 1 ? "1 impact" : $"{n} impacts";
                ShipLogBook.Add(colony, ShipLogBook.BookOf(colony), new ShipLogEntry
                {
                    At = at,
                    Kind = Pulsar4X.Api.ShipLogKind.Own,
                    OtherEntityId = attacker?.Id ?? -1,
                    Text = $"{headline} ({count}) on {installation.GetName()}: {what}.",
                    ReplaySequence = outcome.ReplaySequence,
                    Category = Pulsar4X.Api.LogCategory.Incoming,
                });
            }
        }

        int open = impacts.Count(i => i.SlotId == null);
        if (killed > 0 && colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            ColonyNeeds.Remove(info, killed);
        if (open > 0 || killed > 0)
        {
            string ground = open > 0 ? $"{(open == 1 ? "1 impact" : $"{open} impacts")} on open ground, " : "";
            ShipLogBook.Add(colony, ShipLogBook.BookOf(colony), new ShipLogEntry
            {
                At = at,
                Kind = Pulsar4X.Api.ShipLogKind.Own,
                OtherEntityId = attacker?.Id ?? -1,
                Text = $"{headline}: {ground}{killed} killed.",
                Category = Pulsar4X.Api.LogCategory.Incoming,
            });
        }

        if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var record))
        {
            record = new ColonyStrikeDB();
            colony.SetDataBlob(record);
        }
        record.LastStrikeAt = at;
        record.Impacts += impacts.Count;
        record.Casualties += killed;
        record.InstallationsDestroyed += destroyed;

        int firer = attacker?.FactionOwnerID ?? -1;
        var parties = new List<int> { colony.FactionOwnerID };
        if (firer >= 0 && firer != colony.FactionOwnerID)
            parties.Add(firer);
        game.Events.Publish(Event.Create(EventType.TargetHit, at,
            $"{colonyName} struck from orbit by {source}: {impacts.Count} impacts, {damaged} installations damaged, {destroyed} destroyed, {killed} killed",
            firer >= 0 ? firer : colony.FactionOwnerID, colony.Manager.ManagerID, colony.Id, parties, colony.FactionOwnerID));

        return new ColonyStrikeOutcome(impacts.Count, open, damaged, destroyed, killed, replays);
    }

    /// <summary>
    /// Rolls where each of <paramref name="hits"/> lands on <paramref name="colony"/> (see <see cref="PickTarget"/>, aimed
    /// at <paramref name="aimSlot"/>, spread <paramref name="sigmaM"/>) and strikes. The seed is drawn from the colony's system.
    /// </summary>
    public static ColonyStrikeOutcome Land(Entity colony, IReadOnlyList<DamageEvent> hits, string? aimSlot, double sigmaM, Entity? attacker, string source, DateTime at)
    {
        var rng = new Pcg32Random(unchecked((ulong)colony.Manager.RNG.NextInt64()));
        var impacts = new List<GroundImpact>(hits.Count);
        foreach (var hit in hits)
        {
            var (installation, lateral) = PickTarget(colony, aimSlot, sigmaM, rng);
            impacts.Add(new GroundImpact(hit, installation?.SlotId, lateral));
        }
        return Strike(colony, impacts, attacker, source, at, unchecked((ulong)rng.NextInt64()));
    }

    /// <summary>The installation a weapon's fire control is aimed at (its <see cref="FireControlAbilityState.AimSlotId"/>), or null.</summary>
    public static string? AimOf(WeaponState? weapon)
        => (weapon?.ParentState as FireControlAbilityState)?.AimSlotId;
}

/// <summary>A colony's record of strikes from orbit: when it was last struck and what it has lost. Read by <see cref="ColonyNeeds.Breakdown"/>.</summary>
public class ColonyStrikeDB : BaseDataBlob
{
    [Newtonsoft.Json.JsonProperty] public DateTime LastStrikeAt { get; internal set; }
    [Newtonsoft.Json.JsonProperty] public long Impacts { get; internal set; }
    [Newtonsoft.Json.JsonProperty] public long Casualties { get; internal set; }
    [Newtonsoft.Json.JsonProperty] public long InstallationsDestroyed { get; internal set; }

    /// <summary>True when the colony was struck within <see cref="GroundStrike.BombardedFor"/> of <paramref name="now"/>.</summary>
    public bool RecentlyStruck(DateTime now) => LastStrikeAt != default && now - LastStrikeAt <= GroundStrike.BombardedFor && now >= LastStrikeAt;

    public override object Clone() => new ColonyStrikeDB
    {
        LastStrikeAt = LastStrikeAt,
        Impacts = Impacts,
        Casualties = Casualties,
        InstallationsDestroyed = InstallationsDestroyed,
    };
}
