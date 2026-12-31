using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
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
public sealed record GroundImpact(DamageEvent Hit, string? SlotId, double LateralM)
{
    /// <summary>How the hit came down: the side, the angle, what it was (null: not known).</summary>
    public GroundApproach? Approach { get; init; }
    /// <summary>A kinetic round as it reached the top of the air, before <see cref="GroundStrike.ThroughTheAir"/> (null: no air, or not a round).</summary>
    public KineticHit? Fired { get; init; }
    /// <summary>That round's fall through the air and what came out of it (null with <see cref="Fired"/>).</summary>
    public ImpactEntryOutcome? Entry { get; init; }
}

/// <summary>
/// How a strike's hits came down on the colony (docs/plans/colony-impact.md §4.4), for the air and the cinematic.
/// </summary>
/// <param name="FromBearingDeg">The side they came from, degrees clockwise from north at the colony.</param>
/// <param name="AngleDeg">Their path's angle above the horizontal there.</param>
public sealed record GroundApproach(double FromBearingDeg, double AngleDeg)
{
    /// <summary>The hits already came through the air (a missile's own fall, a beam's transmission): <see cref="GroundStrike.Strike"/> leaves them.</summary>
    public bool CameThroughTheAir { get; init; }
    /// <summary>A missile's fall through the air (<see cref="MissileEntry"/>), and its speed at the top of the air.</summary>
    public MissileEntryOutcome? MissileFall { get; init; }
    public double MissileSpeedMs { get; init; }
    /// <summary>The hits are a beam's, from this far away along the path (its slant range), m.</summary>
    public double BeamRangeM { get; init; }
    public bool Beam => BeamRangeM > 0;
}

/// <summary>What a strike on a colony did.</summary>
/// <param name="Replays">The replay of the strike's one resolve on the colony's side cut (none when no installation was struck), -1 when none was captured.</param>
public sealed record ColonyStrikeOutcome(int Impacts, int OpenGroundImpacts, int InstallationsDamaged, int InstallationsDestroyed, long Casualties,
    IReadOnlyList<long> Replays);

/// <summary>
/// Space-to-ground combat (docs/plans/space-to-ground-combat.md): the rules for a ship striking a colony on the body it
/// orbits, the geometry of the strike, which installation each hit lands on, the casualties, and resolving the hits
/// against the colony's <see cref="ColonyStrikeSite"/> (its whole side cut) through <see cref="DamageService.ResolveBody"/>.
/// <para>Geometry (docs/plans/colony-impact.md §4.4): the colony must be above the ship's horizon (<see cref="InSightOf(Vector3, Entity)"/>).
/// A round flies the arc from the ship's real position and velocity to the site (<see cref="Ballistic"/>), and comes down through
/// the air (<see cref="ThroughTheAir"/>); its angle and the side it comes from go to the hit replay's cinematic. The damage on the
/// installations is still resolved straight down onto the colony's side cut (the damage engines take no heading).</para>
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

    /// <summary>A colony, or a ground battle: what is on a body's surface to be struck from orbit.</summary>
    public static bool IsGroundTarget(Entity? entity) => entity != null && (entity.HasDataBlob<ColonyInfoDB>() || IsBattle(entity));

    /// <summary>
    /// A battle has no installations and no people of its own: what comes down on it waits in its ledger for the clash
    /// (<see cref="Pulsar4X.GroundCombat.BattleStrikes"/>), and only guns and missiles fire at it, no beams.
    /// </summary>
    public static bool IsBattle(Entity? entity) => entity != null && entity.HasDataBlob<Pulsar4X.GroundCombat.GroundBattleDB>();

    /// <summary>The body a colony or a ground battle is on.</summary>
    public static Entity? BodyOf(Entity colony)
        => colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : IsBattle(colony) && colony.TryGetDataBlob<PositionDB>(out var place) ? place.Parent : null;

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

    /// <summary>
    /// A strike from orbit: the shooter's altitude, the colony's up, the shooter's velocity relative to the body, and the body.
    /// <see cref="ShooterOffset"/> is the shooter's position relative to the body's centre.
    /// </summary>
    public readonly record struct StrikeGeometry(double AltitudeM, Vector3 Up, Vector3 ShooterVelocity, double Mu, double BodyRadiusM, Entity Body)
    {
        public Vector3 ShooterOffset { get; init; }
    }

    /// <summary>
    /// True when the colony's site is above the horizon from <paramref name="observerAbsolute"/> (an absolute position), so nothing
    /// of the body stands between them (docs/plans/space-to-ground-combat.md, line of sight). The site is the colony's own place on
    /// its body (<see cref="ColonySites"/>, its <see cref="PositionDB"/>): the observer must be above the site's horizontal plane,
    /// (observer − site) · up > 0. A colony with no body, or not on its surface, is always in sight. Air and terrain are not
    /// counted.
    /// </summary>
    public static bool InSightOf(Vector3 observerAbsolute, Entity colony)
    {
        var body = BodyOf(colony);
        if (body == null || !body.TryGetDataBlob<PositionDB>(out var bodyPos) || !colony.TryGetDataBlob<PositionDB>(out var colonyPos))
            return true;
        var site = colonyPos.AbsolutePosition - bodyPos.AbsolutePosition;
        if (!(site.Length() > 0))
            return true;
        var up = site / site.Length();
        return Vector3.Dot(observerAbsolute - colonyPos.AbsolutePosition, up) > 0;
    }

    /// <summary><see cref="InSightOf(Vector3, Entity)"/> from <paramref name="observer"/>'s position. A colony always sees itself and its own body's other colonies are not judged here (true).</summary>
    public static bool InSightOf(Entity observer, Entity colony)
    {
        if (!observer.IsValid || observer == colony || !observer.TryGetDataBlob<PositionDB>(out var pos))
            return true;
        if (IsGroundTarget(observer))
            return true;
        return InSightOf(pos.AbsolutePosition, colony);
    }

    /// <summary>
    /// True when <paramref name="shooter"/> can strike <paramref name="colony"/> from where it is: it is not a colony itself,
    /// it orbits (is a position child of) the colony's body, above the surface and no higher than <see cref="MaxStrikeAltitudeM"/>,
    /// and the colony's site is above its horizon (<see cref="InSightOf(Vector3, Entity)"/>).
    /// </summary>
    public static bool TryGetGeometry(Entity shooter, Entity colony, out StrikeGeometry geometry)
        => TryGetGeometry(shooter, colony, out geometry, out _);

    /// <summary>Why <see cref="TryGetGeometry(Entity, Entity, out StrikeGeometry)"/> says no.</summary>
    public enum StrikeBlock { None, NotInOrbit, TooHigh, BelowHorizon }

    /// <summary>
    /// <see cref="TryGetGeometry(Entity, Entity, out StrikeGeometry)"/>, with the reason when it cannot strike. The geometry is
    /// filled whenever the shooter orbits the colony's body (<paramref name="block"/> not <see cref="StrikeBlock.NotInOrbit"/>),
    /// even when it cannot strike, so a missile can work out an arc round the horizon.
    /// </summary>
    public static bool TryGetGeometry(Entity shooter, Entity colony, out StrikeGeometry geometry, out StrikeBlock block)
    {
        geometry = default;
        block = StrikeBlock.NotInOrbit;
        var body = BodyOf(colony);
        // A colony on the same body is on the ground, not in orbit over it.
        if (body == null || !body.IsValid || !shooter.IsValid || IsGroundTarget(shooter) || !shooter.TryGetDataBlob<PositionDB>(out var pos) || pos.Parent != body
            || !body.TryGetDataBlob<MassVolumeDB>(out var mv) || !colony.TryGetDataBlob<PositionDB>(out var colonyPos))
            return false;
        if (!body.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var bodyPos = positionDB.AbsolutePosition;
        var rel = pos.AbsolutePosition - bodyPos;
        double altitude = rel.Length() - mv.RadiusInM;
        var colonyRel = colonyPos.AbsolutePosition - bodyPos;
        var up = colonyRel.Length() > 0 ? colonyRel / colonyRel.Length() : rel / rel.Length();
        Vector3 velocity;
        try
        {
            // The shooter is the body's position child: its velocity relative to its parent is relative to the body. (For an
            // orbit, GetAbsoluteFutureVelocity also gives the parent-relative velocity, so the body's must not be taken off.)
            velocity = MoveMath.GetRelativeFutureVelocity(shooter, shooter.StarSysDateTime);
        }
        catch (Exception)
        {
            velocity = Vector3.Zero;
        }
        geometry = new StrikeGeometry(altitude, up, velocity, GeneralMath.StandardGravitationalParameter(mv.MassDry), mv.RadiusInM, body) { ShooterOffset = rel };
        if (!(altitude >= 0) || altitude > MaxStrikeAltitudeM(body))
            block = StrikeBlock.TooHigh;
        else if (!InSightOf(pos.AbsolutePosition, colony))
            block = StrikeBlock.BelowHorizon;
        else
            block = StrikeBlock.None;
        return block == StrikeBlock.None;
    }

    /// <summary>
    /// A round's flight from the shooter to the colony (<see cref="Ballistic"/>).
    /// <list type="bullet">
    /// <item><see cref="AimDirection"/>: the unit direction it is fired along.</item>
    /// <item><see cref="ArrivalVelocity"/>: its velocity relative to the body's turning ground at the colony's site when it reaches
    /// the top of the air (the ground on an airless body), system frame.</item>
    /// <item><see cref="AngleDeg"/>: its angle there above the horizontal.</item>
    /// <item><see cref="FromBearingDeg"/>: the side it comes from, degrees clockwise from north.</item>
    /// <item><see cref="MissM"/>: how far from the site the solved path comes down.</item>
    /// <item><see cref="ComesDown"/>: false when no aim brings it down at all; then nothing else holds.</item>
    /// </list>
    /// </summary>
    public readonly record struct BallisticShot(Vector3 AimDirection, Vector3 ArrivalVelocity, double TimeOfFlightS, double AngleDeg, double FromBearingDeg,
        double MissM, bool ComesDown);

    /// <summary>
    /// The arc a round fired at <paramref name="muzzleMs"/> from the shooter in <paramref name="g"/> flies to the colony's site
    /// (docs/plans/colony-impact.md §4.4). It starts at the shooter's position, at its velocity plus the muzzle speed along the aim,
    /// and falls in the body's point-mass gravity (RK4) until it reaches the top of the air (<see cref="EntryAir"/>; the ground on
    /// an airless body). The aim is an aim point on the plane through the site square to its up (or through the body's centre, when
    /// a round aimed at the site never comes down), solved by Newton's method on where the round comes down: the change in the
    /// landing point for a kilometre's move of the aim point is flown, the step taken, and halved while it makes the miss worse
    /// (at most <see cref="AimIterations"/> steps, keeping the best). A slow round from high up may not reach the site at all:
    /// <see cref="BallisticShot.MissM"/> is then large and the caller holds fire (<see cref="AimToleranceM"/>). The air from its top
    /// down is <see cref="AtmosphericEntry"/>'s, at <see cref="Strike"/>. The angle and the side it comes from are relative to the
    /// turning ground (<see cref="ColonySurfacePatch.GroundVelocity"/>).
    /// </summary>
    public static BallisticShot Ballistic(StrikeGeometry g, double muzzleMs)
    {
        double top = EntryAir.Of(g.Body)?.TopM ?? 0;
        double stopR = g.BodyRadiusM + top;
        var p0 = g.ShooterOffset;
        var target = g.Up * stopR;
        var e1 = Vector3.Cross(g.Up, new Vector3(0, 0, 1));
        e1 = e1.Length() > 1e-6 ? Vector3.Normalise(e1) : new Vector3(1, 0, 0);
        var e2 = Vector3.Cross(g.Up, e1);
        var origin = target;
        BallisticShot best = default;
        double bestMiss = double.PositiveInfinity;
        // Flies the round aimed at origin + a e1 + b e2: its miss along e1 and e2 (where it comes down less the site), or null.
        (double X, double Y)? Try(double a, double b)
        {
            var aim = Vector3.Normalise(origin + e1 * a + e2 * b - p0);
            if (!Fly(p0, g.ShooterVelocity + aim * muzzleMs, g.Mu, stopR, out var at, out var v, out double t))
                return null;
            var off = at - target;
            double x = Vector3.Dot(off, e1), y = Vector3.Dot(off, e2);
            double miss = Math.Sqrt(x * x + y * y);
            if (miss < bestMiss)
            {
                bestMiss = miss;
                best = new BallisticShot(aim, v, t, 0, 0, miss, true);
            }
            return (x, y);
        }
        double a = 0, b = 0;
        var f = Try(a, b);
        if (f == null)
        {
            // Aimed at the site, it never comes down: aim about the body's centre instead.
            origin = Vector3.Zero;
            f = Try(a, b);
        }
        const double probeM = 1000;
        for (int i = 0; i < AimIterations && f is { } here && bestMiss > 1; i++)
        {
            var fa = Try(a + probeM, b);
            var fb = Try(a, b + probeM);
            if (fa is not { } da || fb is not { } db)
                break;
            // The Jacobian, landing point per metre of aim point, and its inverse applied to the miss.
            double j11 = (da.X - here.X) / probeM, j21 = (da.Y - here.Y) / probeM;
            double j12 = (db.X - here.X) / probeM, j22 = (db.Y - here.Y) / probeM;
            double det = j11 * j22 - j12 * j21;
            if (!(Math.Abs(det) > 1e-12))
                break;
            double sa = -(j22 * here.X - j12 * here.Y) / det;
            double sb = -(-j21 * here.X + j11 * here.Y) / det;
            double missHere = Math.Sqrt(here.X * here.X + here.Y * here.Y);
            (double X, double Y)? next = null;
            for (int half = 0; half < 6; half++, sa /= 2, sb /= 2)
            {
                next = Try(a + sa, b + sb);
                if (next is { } n && Math.Sqrt(n.X * n.X + n.Y * n.Y) < missHere)
                    break;
                next = null;
            }
            if (next == null)
                break;
            a += sa;
            b += sb;
            f = next;
        }
        if (!best.ComesDown)
            return best;
        var up = new Vec3d(g.Up.X, g.Up.Y, g.Up.Z);
        var ground = ColonySurfacePatch.GroundVelocity(g.Body, up, g.BodyRadiusM);
        var arrival = best.ArrivalVelocity - new Vector3(ground.X, ground.Y, ground.Z);
        var patch = ColonySurfacePatch.At(g.Body.Id, "", g.BodyRadiusM, 1, up);
        var (angle, from) = patch.Incoming(new Vec3d(arrival.X, arrival.Y, arrival.Z));
        return best with { ArrivalVelocity = arrival, AngleDeg = angle, FromBearingDeg = from };
    }

    /// <summary>Aim corrections (Newton steps) <see cref="Ballistic"/> tries.</summary>
    public const int AimIterations = 12;

    /// <summary>A gun or a missile does not fire at a colony when the best arc it has comes down further than this from the site, m.</summary>
    public const double AimToleranceM = 1000;

    /// <summary>
    /// A coasting body from <paramref name="p"/> at <paramref name="v"/> (body-centred, m and m/s) in a point mass's gravity, flown
    /// until it comes down to <paramref name="stopR"/> from the centre. Returns false when it does not within six hours, or when it
    /// climbs past ten times its start.
    /// </summary>
    static bool Fly(Vector3 p, Vector3 v, double mu, double stopR, out Vector3 at, out Vector3 arrival, out double timeS)
    {
        at = p;
        arrival = v;
        timeS = 0;
        double r0 = p.Length();
        if (r0 <= stopR)
            return true;
        Vector3 A(Vector3 x)
        {
            double r = x.Length();
            return x * (-mu / (r * r * r));
        }
        double t = 0;
        while (t < 6 * 3600)
        {
            double r = p.Length();
            if (r > 10 * r0)
                return false;
            double speed = Math.Max(v.Length(), 1);
            double h = Math.Clamp(0.02 * (r - stopR) / speed, 0.002, 5);
            var k1v = A(p);
            var k1p = v;
            var k2v = A(p + k1p * (h / 2));
            var k2p = v + k1v * (h / 2);
            var k3v = A(p + k2p * (h / 2));
            var k3p = v + k2v * (h / 2);
            var k4v = A(p + k3p * h);
            var k4p = v + k3v * h;
            var np = p + (k1p + k2p * 2 + k3p * 2 + k4p) * (h / 6);
            var nv = v + (k1v + k2v * 2 + k3v * 2 + k4v) * (h / 6);
            double nr = np.Length();
            if (nr <= stopR)
            {
                double u = (r - stopR) / Math.Max(r - nr, 1e-12);
                at = p + (np - p) * u;
                arrival = v + (nv - v) * u;
                timeS = t + h * u;
                return true;
            }
            p = np;
            v = nv;
            t += h;
        }
        return false;
    }

    /// <summary>
    /// Share of a beam's energy that gets through the body's atmosphere to the ground, coming down at <paramref name="elevationDeg"/>
    /// above the horizon: exp(−<see cref="BeamExtinctionPerAtm"/> × pressure in atm × air mass). The air mass is 1/sin(elevation),
    /// at most <see cref="MaxAirMass"/> (a plane-parallel atmosphere; verify). Wavelength is not counted. A default, flagged in
    /// docs/plans/colony-impact.md §4.5.
    /// </summary>
    public static double BeamTransmission(Entity body, double elevationDeg = 90)
    {
        if (!body.TryGetDataBlob<AtmosphereDB>(out var air) || !(air.Pressure > 0))
            return 1;
        double sin = Math.Sin(Math.Clamp(elevationDeg, 0, 90) * Math.PI / 180);
        double mass = Math.Min(MaxAirMass, 1 / Math.Max(sin, 1e-9));
        return Math.Exp(-BeamExtinctionPerAtm * air.Pressure * mass);
    }

    /// <summary>The longest path through the air a beam is counted with, in vertical air columns (near the horizon; Pulsar's choice).</summary>
    public const double MaxAirMass = 38;

    /// <summary>
    /// How high <paramref name="observerAbsolute"/> stands above <paramref name="colony"/>'s horizon, degrees (90: overhead; negative:
    /// below the horizon).
    /// </summary>
    public static double ElevationDeg(Vector3 observerAbsolute, Entity colony)
    {
        var body = BodyOf(colony);
        if (body == null || !body.TryGetDataBlob<PositionDB>(out var bodyPos) || !colony.TryGetDataBlob<PositionDB>(out var colonyPos))
            return 90;
        var site = colonyPos.AbsolutePosition - bodyPos.AbsolutePosition;
        var line = observerAbsolute - colonyPos.AbsolutePosition;
        if (!(site.Length() > 0) || !(line.Length() > 0))
            return 90;
        return Math.Asin(Math.Clamp(Vector3.Dot(line, site) / (line.Length() * site.Length()), -1, 1)) * 180 / Math.PI;
    }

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

    /// <summary>
    /// Ground within which an impact of <paramref name="energyJ"/> kills, m² (blast scaling on its TNT equivalent). A blast
    /// <paramref name="heightM"/> up kills inside the circle where its lethal sphere meets the ground.
    /// </summary>
    public static double LethalAreaM2(double energyJ, double heightM = 0)
    {
        double r = LethalRadiusMPerCubeRootKg * Math.Cbrt(Math.Max(0, energyJ) / TntJPerKg);
        return Math.PI * Math.Max(0, r * r - heightM * heightM);
    }

    /// <summary>The height a hit goes off above the ground: a blast's standoff, else 0.</summary>
    static double HeightOf(DamageEvent hit) => hit is BlastHit b && !b.IsContact ? b.StandoffM : 0;

    /// <summary>
    /// A kinetic round brought through <paramref name="colony"/>'s air (docs/plans/colony-impact.md §4.3). It is the
    /// <see cref="AtmosphericEntry"/> of <see cref="ColonyImpact.AfterEntry"/>, from the top of the air at its speed and angle.
    /// Its strength and ablation heat come from its material's PartMat (steel when it names none).
    /// <list type="bullet">
    /// <item>It reaches the ground: it lands slowed and ablated, along the same line.</item>
    /// <item>It breaks up and bursts in the air: a blast at that height, with the energy it had when it broke up.</item>
    /// <item>It skips back out of the air without bursting or reaching the ground: returns null (no impact).</item>
    /// </list>
    /// Anything else, or a body with no air, is returned unchanged. The round as it came in is kept in <see cref="GroundImpact.Fired"/>.
    /// </summary>
    public static GroundImpact? ThroughTheAir(Entity colony, GroundImpact impact)
    {
        if (impact.Hit is not KineticHit k || !(k.MassKg > 0) || impact.Fired != null || impact.Approach?.CameThroughTheAir == true)
            return impact;
        var body = BodyOf(colony);
        if (body == null || EntryAir.Of(body) == null || !body.TryGetDataBlob<MassVolumeDB>(out var mv))
            return impact;
        double speed = k.RelativeVelocityMs.Length;
        if (!(speed > 1))
            return impact;
        var spec = ColonyImpact.RoundSpec(k, "round");
        double g = body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.Gravity > 0 ? info.Gravity : ColonySurfacePatch.DefaultGravityMs2;
        var entry = ColonyImpact.AfterEntry(spec, body, colony.Manager?.Game?.StartingGameData, mv.RadiusInM, g);
        if (entry.Skipped)
            return null;
        var landed = entry.Effective;
        DamageEvent hit;
        if (entry.AirBurst)
            hit = Blast(landed.EnergyJ, entry.BurstAltitudeM, false, 0, k.SourceId);
        else
            hit = k with
            {
                MassKg = landed.MassKg,
                RelativeVelocityMs = k.RelativeVelocityMs * (landed.SpeedMs / speed),
                ProjectileRadiusM = landed.RockDiameterM / 2,
            };
        return impact with { Hit = hit, Fired = k, Entry = entry };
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
        // Kinetic rounds come down through the air first: what reaches the ground, or bursts above it, is what strikes.
        // Rounds that skip back out of the air do not land.
        impacts = impacts.Select(i => ThroughTheAir(colony, i)).OfType<GroundImpact>().ToList();
        if (impacts.Count == 0)
            return new ColonyStrikeOutcome(0, 0, 0, 0, 0, Array.Empty<long>());
        var game = colony.Manager.Game;
        var rng = new Pcg32Random(seed);
        string headline = ShipCombatLog.HitHeadline(colony, attacker, source).Replace("Hit by ", "Struck from orbit by ");
        string colonyName = colony.GetOwnersName();
        bool capture = game.Damage.ShouldCaptureReplay(colony);

        // Casualties first, from the colony as it was: every impact kills on the ground round it, wherever it lands.
        double expected = impacts.Sum(i => LethalAreaM2(i.Hit.IncomingEnergyJ, HeightOf(i.Hit))) * UrbanDensityPerM2;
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
            // The strike's aftermath stands on the saved layout, made now if the colony has none yet.
            Pulsar4X.Colonies.Layout.ColonyLayouts.Ensure(colony);
            var site = ColonyStrikeSite.Build(colony, struck);
            var events = onInstallations.Select(i => site.Aim(i.Hit, i.SlotId!, i.LateralM)).ToList();
            string? engineId = events.Sum(e => e.IncomingEnergyJ) > MaxEngineEnergyJ ? SimpleDamageEngine.EngineId : null;
            var before = instances.BySlot.ToDictionary(kv => kv.Key, kv => (kv.Value, kv.Value.HealthPercent), StringComparer.Ordinal);
            string names = string.Join(", ", struck.Select(site.SlotName).Distinct());
            // The Hit Replay gets the impact cinematic of the heaviest kinetic round on an installation (docs/plans/colony-impact.md §4.3).
            // A missile's or a beam's strike: its heaviest hit, of any kind; else the heaviest kinetic round.
            var main = onInstallations.Where(i => i.Approach?.MissileFall != null || i.Approach?.Beam == true || (i.Fired ?? i.Hit) is KineticHit)
                .OrderByDescending(i => (i.Fired ?? i.Hit).IncomingEnergyJ).FirstOrDefault();
            string title = $"{headline}: {names}";
            var outcome = game.Damage.ResolveBody(new BodyDamageRequest(site.Scene, site.Health, null, events,
                unchecked((ulong)rng.NextInt64()), at, colony.Id, colonyName, colony.FactionOwnerID, capture, title, site.SlotName, engineId)
            {
                DecorateReplay = main == null ? null
                    : record => record with { Cinematic = ColonyImpact.StrikeCinematic(colony, main, record.Slots, title) },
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
    public static ColonyStrikeOutcome Land(Entity colony, IReadOnlyList<DamageEvent> hits, string? aimSlot, double sigmaM, Entity? attacker, string source, DateTime at,
        GroundApproach? approach = null)
    {
        var rng = new Pcg32Random(unchecked((ulong)colony.Manager.RNG.NextInt64()));
        var impacts = new List<GroundImpact>(hits.Count);
        foreach (var hit in hits)
        {
            var (installation, lateral) = PickTarget(colony, aimSlot, sigmaM, rng);
            impacts.Add(new GroundImpact(hit, installation?.SlotId, lateral) { Approach = approach });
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
