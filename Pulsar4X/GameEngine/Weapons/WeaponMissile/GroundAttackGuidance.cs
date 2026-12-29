using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

/// <summary>
/// A missile with ground attack guidance (its electronics suite's option, <see cref="ElectronicsSuite.GroundAttack"/>) flying from
/// orbit onto a colony (docs/plans/colony-impact.md §4.5, strike follow-ups items 3 and 4). It flies in the game's own Newtonian
/// motion, in the body's gravity; this class says how to steer it. Everything is relative to the body's centre.
/// <list type="number">
/// <item><b>Launch</b> (<see cref="Plan"/>): the smallest burn, along and across its path, after which the path comes down on the
/// colony, counting the retro burn (below) with the Δv that is left. The launch kick is along that burn.</item>
/// <item><b>Course</b>: every <see cref="CourseCheckS"/> it predicts where it comes down (<see cref="Predict"/>) and, when that is
/// more than <see cref="CorrectAboveM"/> off, burns the correction (<see cref="Correction"/>, a Newton step).</item>
/// <item><b>Brake</b> (<see cref="BrakeNow"/>): once the time to the top of the air is no more than the time to burn its brake
/// (plus <see cref="BrakeMarginS"/>), it burns against its path. How much is the design's choice (<see cref="ElectronicsSuite.Brake"/>,
/// strike follow-ups 2 item 1): down to the speed its casing survives the air at (<see cref="SafeEntrySpeedMs"/>), or none, so a
/// kinetic missile keeps its speed; never more than its Δv but the terminal reserve. Each second of the brake it predicts again and tilts the burn by the correction it needs (the brake
/// magnifies small errors: its path into the air is shallow). What is left at the top of the air brakes in the air
/// (<see cref="EntryThrust.Retro"/>).</item>
/// <item><b>Entry</b>: at the top of the air (the ground on an airless body; taken from the prediction in the second before it gets
/// there, so the tick does not decide where it lands) its path is carried on down to the ground on the curved fall
/// <see cref="AtmosphericEntry"/> flies (<see cref="AirPath"/>). Within <see cref="HitRadiusM"/> of the colony it strikes it; else it comes down on
/// open ground.</item>
/// </list>
/// The missile needs an engine it can shut off and relight (<see cref="Movement.NewtonionThrustAtb.CanThrottle"/>): a solid booster
/// cannot correct or brake, so a ground attack missile with one is not launched.
/// </summary>
public static class GroundAttackGuidance
{
    /// <summary>A path coming down within this of the colony's site strikes it, m (the guns' aim tolerance).</summary>
    public const double HitRadiusM = GroundStrike.AimToleranceM;
    /// <summary>The course is corrected when it would come down further than this from the site, m.</summary>
    public const double CorrectAboveM = 150;
    /// <summary>
    /// After the brake the terminal reserve corrects the course when it would come down further than this from the site, m: an
    /// installation is a building some tens of metres across (<see cref="GroundStrike.PickTarget"/>).
    /// </summary>
    public const double TerminalAimM = 3;
    /// <summary>Seconds between course checks.</summary>
    public const double CourseCheckS = 5;
    /// <summary>
    /// A course check this long before the top of the air, or later, aims finely (<see cref="TerminalAimM"/>) rather than within
    /// <see cref="CorrectAboveM"/>: the brake may still be running when the missile reaches the air, so the terminal reserve may never
    /// take over.
    /// </summary>
    public const double LateCourseS = 120;
    /// <summary>
    /// A brake still running this long before the top of the air, or later, is stopped and the terminal reserve aims from then on
    /// (<see cref="TerminalAimM"/>). Otherwise a brake that reaches the air unfinished leaves its coarse tilt (within
    /// <see cref="CorrectAboveM"/>) as the last word on the aim. Tilting the brake itself to a fine aim kept it running to the air
    /// and left the aim worse, so the brake keeps its coarse tilt.
    /// </summary>
    public const double LateBrakeAimS = 4;

    /// <summary>Share of the Δv the launch plan keeps back for course corrections (the rest of what it does not use is the brake).</summary>
    public const double ReserveShare = 0.1;
    /// <summary>
    /// Δv the brake leaves for the last corrections, m/s: after it, down to the top of the air, it corrects every second (the end of
    /// the brake throws the path off most, and with nothing left it could not be put back).
    /// </summary>
    public const double TerminalReserveMs = 150;

    /// <summary>The brake of a missile with <paramref name="dvLeftMs"/> left: all of it but <see cref="TerminalReserveMs"/>.</summary>
    public static double BrakeDv(double dvLeftMs) => Math.Max(0, dvLeftMs - TerminalReserveMs);

    /// <summary>The brake starts this much earlier than the burn time alone, s.</summary>
    public const double BrakeMarginS = 5;
    /// <summary>Retro speeds the launch plan tries, m/s apart.</summary>
    public const double PlanStepMs = 50;
    /// <summary>
    /// The launch plan's path comes into the air at least this steeply, degrees below the horizontal: a grazing path's straight line
    /// to the ground sweeps over it kilometres a second, so the smallest error lands it far off, and it flies through more air.
    /// </summary>
    public const double MinEntryAngleDeg = 15;
    /// <summary>Longest flight a prediction follows, s.</summary>
    public const double MaxFlightS = 3 * 3600;

    /// <summary>
    /// The body: gravity μ, radius, the top of its air above it (0: none), and the colony's site (body-centred, on the surface).
    /// <see cref="Air"/>: the missile's curved fall through the air (null: a straight line from the top of the air to the ground).
    /// </summary>
    public readonly record struct Ground(double Mu, double RadiusM, double TopM, Vector3 Site)
    {
        public double TopR => RadiusM + TopM;
        public AirPath? Air { get; init; }
        /// <summary>
        /// The brake stops once the missile would come into the air no faster than this, m/s (<see cref="BrakeToMsFor"/>): 0 brakes
        /// all it may, infinity not at all.
        /// </summary>
        public double BrakeToMs { get; init; }
        /// <summary>The body's turn: along its pole, radians a second (zero: it does not turn).</summary>
        public Vector3 Spin { get; init; }

        /// <summary>The same with the site where the body's turn has carried it <paramref name="seconds"/> from now.</summary>
        public Ground After(double seconds)
        {
            double angle = Spin.Length() * seconds;
            if (angle == 0)
                return this;
            var pole = Vector3.Normalise(Spin);
            return this with
            {
                Site = Site * Math.Cos(angle) + Vector3.Cross(pole, Site) * Math.Sin(angle) + pole * (Vector3.Dot(pole, Site) * (1 - Math.Cos(angle)))
            };
        }
    }

    /// <summary>The speed a coasting missile at <paramref name="p"/>, <paramref name="v"/> reaches the top of the air at (its energy), m/s.</summary>
    public static double TopSpeed(Vector3 p, Vector3 v, Ground g)
        => Math.Sqrt(Math.Max(0, Vector3.Dot(v, v) + 2 * g.Mu * (1 / g.TopR - 1 / Math.Max(p.Length(), g.TopR))));

    /// <summary>
    /// What the brake burns of <paramref name="availableMs"/> (<see cref="BrakeDv"/>) from <paramref name="p"/>, <paramref name="v"/>: enough
    /// to come into the air at <see cref="Ground.BrakeToMs"/> (<see cref="TopSpeed"/> less it), no more.
    /// </summary>
    public static double BrakeAmount(Vector3 p, Vector3 v, Ground g, double availableMs)
        => Math.Clamp(TopSpeed(p, v, g) - g.BrakeToMs, 0, Math.Max(0, availableMs));

    /// <summary>A casing-safe brake aims this far under the speed the casing just survives at (Pulsar's choice).</summary>
    public const double CasingSafeMargin = 0.9;
    /// <summary>Speeds the casing-safe search tries, m/s.</summary>
    const double SafeSpeedLowMs = 500, SafeSpeedHighMs = 20_000;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OrdnanceDesign, System.Collections.Concurrent.ConcurrentDictionary<int, double>> SafeSpeeds = new();

    /// <summary>
    /// The fastest a missile of <paramref name="design"/> may come into <paramref name="body"/>'s air with its casing holding to the
    /// ground (<see cref="MissileEntry"/>, its terminal reserve's fuel aboard and braking in the air), the slowest of a path at
    /// <see cref="MinEntryAngleDeg"/>, 30° and 45°; bisected. Infinity with no air (nothing to survive), 0 when it fails even at
    /// 500 m/s. Kept per design and body.
    /// </summary>
    public static double SafeEntrySpeedMs(OrdnanceDesign design, Entity body, ModDataStore? data)
        => SafeSpeeds.GetOrCreateValue(design).GetOrAdd(body.Id, _ =>
        {
            var air = EntryAir.Of(body);
            if (air == null)
                return double.PositiveInfinity;
            double fuel = Math.Max(0, design.WetMass - design.DryMass);
            double reserve = design.ExaustVelocity > 0 ? Math.Min(fuel, design.DryMass * (Math.Exp(TerminalReserveMs / design.ExaustVelocity) - 1)) : 0;
            double safe = double.PositiveInfinity;
            foreach (double angle in new[] { MinEntryAngleDeg, 30, 45 })
            {
                bool Survives(double speed) => MissileEntry.Run(air, design.Components, data, design.BodyDiameter_m, design.DryMass + reserve, reserve,
                    design.ExaustVelocity * design.BurnRate, design.ExaustVelocity, speed, angle, MissileEntry.CasingOf(design, data), retro: true).Survives;
                double lo = SafeSpeedLowMs, hi = SafeSpeedHighMs;
                if (Survives(hi))
                    continue;
                if (!Survives(lo))
                    return 0;
                for (int i = 0; i < 14; i++)
                {
                    double mid = (lo + hi) / 2;
                    if (Survives(mid))
                        lo = mid;
                    else
                        hi = mid;
                }
                safe = Math.Min(safe, lo);
            }
            return safe;
        });

    /// <summary>
    /// The speed the brake of a missile of <paramref name="design"/> stops at over <paramref name="body"/> (<see cref="Ground.BrakeToMs"/>):
    /// with <see cref="GroundAttackBrake.CasingSafe"/> its <see cref="SafeEntrySpeedMs"/> × <see cref="CasingSafeMargin"/>; with
    /// <see cref="GroundAttackBrake.None"/> infinity (no brake).
    /// </summary>
    public static double BrakeToMsFor(OrdnanceDesign design, Entity body, ModDataStore? data)
        => ElectronicsSuite.Of(design.Components)?.Brake == GroundAttackBrake.None ? double.PositiveInfinity : SafeEntrySpeedMs(design, body, data) * CasingSafeMargin;

    /// <summary>Hold speeds <see cref="AirFall"/> tries: this many even steps up to the speed it comes into the air at.</summary>
    public const int AirHoldSteps = 16;

    /// <summary>
    /// The fall through the air of a guided ground attack missile that brakes casing-safe (strike follow-ups 3, item 2). The air would
    /// slow it to its terminal speed (a fraction of a km/s) long before the ground, so it pushes along its path with the fuel it has
    /// left to hold a speed (<see cref="EntryThrust.HoldMs"/>): of <see cref="AirHoldSteps"/> holds up to its speed at the top of the
    /// air, the one that brings it to the ground fastest while its casing holds, also at that hold / <see cref="CasingSafeMargin"/>
    /// (so it never flies at the edge of burning up). Too high a hold spends the fuel high up, where the air hardly slows it; the best
    /// hold makes the fuel last to the ground. With no hold better than coasting, it coasts (<see cref="MissileEntry.Run"/> with no thrust).
    /// The path stays in its vertical plane; no lift, no steering.
    /// </summary>
    public static MissileEntryOutcome AirFall(EntryAir air, IEnumerable<(ComponentDesign design, int count)> components, ModDataStore? data, double diameterM,
        double massKg, double fuelKg, double thrustN, double exhaustMs, double speedMs, double angleDeg, MissileCasing casing)
    {
        var parts = components.ToList();
        var best = MissileEntry.Run(air, parts, data, diameterM, massKg, fuelKg, 0, exhaustMs, speedMs, angleDeg, casing);
        if (!(fuelKg > 0 && thrustN > 0 && exhaustMs > 0))
            return best;
        for (int i = 1; i <= AirHoldSteps; i++)
        {
            double hold = speedMs * i / AirHoldSteps;
            var fall = MissileEntry.Run(air, parts, data, diameterM, massKg, fuelKg, thrustN, exhaustMs, speedMs, angleDeg, casing, holdMs: hold);
            if (!fall.Survives || !(fall.Fall.EndSpeedMs > best.Fall.EndSpeedMs))
                continue;
            if (!MissileEntry.Run(air, parts, data, diameterM, massKg, fuelKg, thrustN, exhaustMs, speedMs, angleDeg, casing, holdMs: hold / CasingSafeMargin).Survives)
                continue;
            best = fall;
        }
        return best;
    }

    /// <summary>Speeds <see cref="AirBrakeToMs"/> tries to come into the air at: this far apart, from the casing-safe brake down to <see cref="AirBrakeLowMs"/>, m/s.</summary>
    public const double AirBrakeStepMs = 250, AirBrakeLowMs = 1000;

    /// <summary>
    /// The speed a guided ground attack missile that brakes casing-safe brakes to before the air (strike follow-ups 3, item 2), chosen
    /// once it is on its way down (coming into the air at <paramref name="topSpeedMs"/> and <paramref name="angleDeg"/> unbraked, now
    /// <paramref name="massKg"/> with <paramref name="dvLeftMs"/>). Coming in at its casing-safe speed, its casing is nearly used up by
    /// the time it is low, so it cannot push on through the thick air and falls to its terminal speed. Braking harder costs fuel but
    /// saves casing for the push. Each speed from the casing-safe brake down to <see cref="AirBrakeLowMs"/> (<see cref="AirBrakeStepMs"/>
    /// apart, while its Δv but the terminal reserve covers the brake) is flown through the air with the fuel left after that brake and
    /// the reserve (<see cref="AirFall"/>), and the one that reaches the ground fastest with its casing holding is taken. None: the
    /// casing-safe brake (<see cref="BrakeToMsFor"/>, also for a design that does not brake or a body with no air).
    /// </summary>
    public static double AirBrakeToMs(OrdnanceDesign design, Entity body, ModDataStore? data, double topSpeedMs, double angleDeg, double massKg, double dvLeftMs)
    {
        double casingSafe = BrakeToMsFor(design, body, data);
        var air = EntryAir.Of(body);
        double ve = design.ExaustVelocity;
        if (air == null || !double.IsFinite(casingSafe) || !(ve > 0))
            return casingSafe;
        var casing = MissileEntry.CasingOf(design, data);
        double best = casingSafe, bestEnd = -1;
        for (double e = Math.Min(casingSafe, topSpeedMs); e >= AirBrakeLowMs; e -= AirBrakeStepMs)
        {
            double brake = Math.Max(0, topSpeedMs - e);
            if (brake > BrakeDv(dvLeftMs))
                break;
            double fuel = Math.Max(0, massKg * Math.Exp(-(brake + TerminalReserveMs) / ve) - design.DryMass);
            var fall = AirFall(air, design.Components, data, design.BodyDiameter_m, design.DryMass + fuel, fuel, ve * design.BurnRate, ve, e, angleDeg, casing);
            if (fall.Survives && fall.Fall.EndSpeedMs > bestEnd)
            {
                best = e;
                bestEnd = fall.Fall.EndSpeedMs;
            }
        }
        return best;
    }

    /// <summary>
    /// How far over the ground a missile's fall through the air carries it from where it comes into the air
    /// (<see cref="AtmosphericEntry.DownrangeM"/>: the air slows it and its path turns down, so it lands well short of its straight entry
    /// line), by its speed and angle at the top of the air. A fall costs a fraction of a millisecond and a launch plan predicts a few
    /// hundred, so falls are flown once on a grid (<see cref="SpeedStepMs"/>, <see cref="AngleStepDeg"/>) as they are asked for and
    /// read between its nodes. One per design and body (<see cref="For"/>).
    /// </summary>
    public sealed class AirPath
    {
        public const double SpeedStepMs = 250, AngleStepDeg = 2.5;
        readonly EntryAir _air;
        readonly EntryRock _body;
        readonly double _massKg;
        readonly Dictionary<(int, int), double> _nodes = new();

        public AirPath(EntryAir air, EntryRock body, double massKg)
        {
            _air = air;
            _body = body;
            _massKg = massKg;
        }

        double Node(int speed, int angle)
        {
            lock (_nodes)
            {
                if (!_nodes.TryGetValue((speed, angle), out double d))
                {
                    d = AtmosphericEntry.Run(_air, _body, Math.Max(speed * SpeedStepMs, 10), Math.Min(5 + angle * AngleStepDeg, 90), _massKg, null).DownrangeM;
                    _nodes[(speed, angle)] = d;
                }
                return d;
            }
        }

        /// <summary>The distance over the ground (at the surface) from under the top of the air to where it comes down, m.</summary>
        public double DownrangeM(double speedMs, double angleDeg)
        {
            double s = Math.Max(0, speedMs) / SpeedStepMs, a = (Math.Clamp(angleDeg, 5, 90) - 5) / AngleStepDeg;
            int s0 = (int)Math.Floor(s), a0 = Math.Min((int)Math.Floor(a), (int)((90 - 5) / AngleStepDeg) - 1);
            double u = s - s0, w = a - a0;
            return (1 - u) * ((1 - w) * Node(s0, a0) + w * Node(s0, a0 + 1)) + u * ((1 - w) * Node(s0 + 1, a0) + w * Node(s0 + 1, a0 + 1));
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OrdnanceDesign, System.Collections.Concurrent.ConcurrentDictionary<int, AirPath?>> Cache = new();

        /// <summary>
        /// The fall of a missile of <paramref name="design"/> through <paramref name="body"/>'s air (its casing and size from the mod data,
        /// <see cref="MissileEntry.BodyOf"/>; its dry mass: it comes into the air with little fuel); null with no air.
        /// </summary>
        public static AirPath? For(OrdnanceDesign design, Entity body, ModDataStore? data)
            => Cache.GetOrCreateValue(design).GetOrAdd(body.Id, _ =>
            {
                var air = EntryAir.Of(body);
                if (air == null)
                    return null;
                double d = Math.Max(design.BodyDiameter_m, 0.01);
                return new AirPath(air, MissileEntry.BodyOf(MissileEntry.CasingOf(design, data), data, d, design.DryMass), design.DryMass);
            });
    }

    /// <summary>The missile's engine: full thrust and exhaust speed.</summary>
    public readonly record struct Motor(double ThrustN, double ExhaustMs);

    /// <summary>
    /// A predicted fall: it comes down (else nothing else holds), where on the ground (its straight path through the air), where and
    /// how fast it reaches the top of the air, when, how far from the site, and the brake Δv still unburned there.
    /// </summary>
    public readonly record struct Fall(bool ComesDown, Vector3 GroundPoint, Vector3 TopPoint, Vector3 TopVelocity, double TimeS, double MissM, double BrakeLeftMs)
    {
        /// <summary>How steeply it comes into the air, degrees below the horizontal.</summary>
        public double EntryAngleDeg => ComesDown && TopVelocity.Length() > 0
            ? Math.Asin(Math.Clamp(-Vector3.Dot(Vector3.Normalise(TopPoint), Vector3.Normalise(TopVelocity)), -1, 1)) * 180 / Math.PI
            : 0;
    }

    /// <summary>
    /// The launch: the velocity change (the kick along it and the engine's burn), and the fall it gives. <see cref="CoastS"/> above 0:
    /// launched now with its kick against its path, it coasts that long and then burns <see cref="DeltaV"/> (the engine's alone).
    /// </summary>
    public readonly record struct LaunchPlan(Vector3 DeltaV, Fall Fall, double BrakeMs)
    {
        public double CoastS { get; init; }
        /// <summary>From the launch to the top of the air, s.</summary>
        public double StrikeInS => CoastS + Fall.TimeS;
    }

    /// <summary>Coast plans try burn times this share of an orbit apart.</summary>
    public const int CoastSamplesPerOrbit = 72;
    /// <summary>A coast plan coasts at most this many orbits.</summary>
    public const double MaxCoastOrbits = 1.5;
    /// <summary>A launcher with no plan at all onto a colony asks again for a coast plan after this, s (one costs about a tenth of a second).</summary>
    public const double NoPlanRetryS = 60;

    /// <summary><paramref name="p"/>, <paramref name="v"/> after coasting <paramref name="seconds"/> in point-mass gravity <paramref name="mu"/> (RK4, steps of at most 10 s).</summary>
    public static (Vector3 P, Vector3 V) Coast(Vector3 p, Vector3 v, double mu, double seconds)
    {
        int n = Math.Max(1, (int)Math.Ceiling(seconds / 10));
        double h = seconds / n;
        Vector3 A(Vector3 x) => x * (-mu / Math.Pow(x.Length(), 3));
        for (int i = 0; i < n && seconds > 0; i++)
        {
            var k1v = A(p);
            var k1p = v;
            var k2v = A(p + k1p * (h / 2));
            var k2p = v + k1v * (h / 2);
            var k3v = A(p + k2p * (h / 2));
            var k3p = v + k2v * (h / 2);
            var k4v = A(p + k3p * h);
            var k4p = v + k3v * h;
            p += (k1p + k2p * 2 + k3p * 2 + k4p) * (h / 6);
            v += (k1v + k2v * 2 + k3v * 2 + k4v) * (h / 6);
        }
        return (p, v);
    }

    /// <summary>
    /// The burn (<see cref="Plan"/>) onto the site where the turning body will have carried it when the missile comes down, for a burn
    /// <paramref name="waitS"/> from now: planned on a first guess of the fall's time, then again on the time that plan takes.
    /// </summary>
    public static LaunchPlan? PlanOnto(Vector3 p, Vector3 v, Ground g, Motor m, double wetMassKg, double budgetMs, double kickMs, double waitS = 0)
    {
        double fallS = 600;
        LaunchPlan? plan = null;
        for (int i = 0; i < 4; i++)
        {
            plan = Plan(p, v, g.After(waitS + fallS), m, wetMassKg, budgetMs, kickMs);
            if (plan is not { } found || Math.Abs(found.Fall.TimeS - fallS) < 1)
                break;
            fallS = found.Fall.TimeS;
        }
        return plan;
    }

    /// <summary>
    /// Launch now, burn later (strike follow-ups 2, item 2): the missile leaves with its kick against its path and coasts round its orbit;
    /// after each <see cref="CoastSamplesPerOrbit"/>th of an orbit (up to <see cref="MaxCoastOrbits"/>) the burn it would then need is
    /// planned (<see cref="Plan"/>, the same reserve rules, with the engine's Δv alone). Of the first run of burn times that hold and
    /// reach the top of the air no sooner than <paramref name="notBeforeS"/> after the launch, the one with the smallest burn is the
    /// plan (the site is in reach for a few minutes of its orbit; the first of them needs the largest burn and leaves the least brake). Null when none holds (not enough Δv, or the site
    /// out of its reach across its path), or when its orbit is not closed.
    /// </summary>
    public static LaunchPlan? PlanLater(Vector3 p, Vector3 v, Ground g, Motor m, double wetMassKg, double budgetMs, double kickMs, double notBeforeS = 0)
    {
        if (!(budgetMs > 0) || !(v.Length() > 0))
            return null;
        v -= Vector3.Normalise(v) * kickMs;
        double energy = Vector3.Dot(v, v) / 2 - g.Mu / p.Length();
        if (!(energy < 0))
            return null;
        double a = -g.Mu / (2 * energy);
        double period = 2 * Math.PI * Math.Sqrt(a * a * a / g.Mu);
        double step = period / CoastSamplesPerOrbit;
        // A strike asked for later: start coasting about an orbit before it (no fall from orbit takes longer).
        double t = Math.Max(0, notBeforeS - period);
        if (t > 0)
            (p, v) = Coast(p, v, g.Mu, t);
        LaunchPlan? best = null;
        for (double end = t + MaxCoastOrbits * period; t <= end; t += step)
        {
            if (p.Length() <= g.TopR)
                break;
            if (PlanOnto(p, v, g, m, wetMassKg, budgetMs, 0, t) is { } plan && t + plan.Fall.TimeS >= notBeforeS)
            {
                // Of the burn times that hold, the one with the smallest burn: it keeps the most for the brake.
                if (best == null || plan.DeltaV.Length() < best.Value.DeltaV.Length())
                    best = plan with { CoastS = t };
            }
            else if (best != null)
                break;
            (p, v) = Coast(p, v, g.Mu, step);
        }
        return best;
    }

    /// <summary>
    /// The brake starts now: its path is coming down, and at the rate it comes down it reaches the top of the air within the time its
    /// engine needs to burn <paramref name="brakeDvMs"/> (from <paramref name="massKg"/>; Tsiolkovsky) plus <see cref="BrakeMarginS"/>.
    /// </summary>
    public static bool BrakeNow(Vector3 p, Vector3 v, Ground g, Motor m, double massKg, double brakeDvMs)
    {
        if (!(m.ThrustN > 0) || !(massKg > 0) || !(m.ExhaustMs > 0))
            return false;
        double r = p.Length();
        double down = -Vector3.Dot(v, p) / r;
        if (!(down > 0))
            return false;
        double burn = m.ExhaustMs * massKg / m.ThrustN * (1 - Math.Exp(-Math.Max(0, brakeDvMs) / m.ExhaustMs));
        // With nothing to brake the terminal corrections still start in time.
        return (r - g.TopR) / down <= Math.Max(burn + BrakeMarginS, brakeDvMs > 0 ? 0 : TerminalLeadS);
    }

    /// <summary>A missile with no brake to burn starts its terminal corrections this long before the top of the air, s.</summary>
    public const double TerminalLeadS = 30;

    /// <summary>Where a straight path from <paramref name="p"/> along <paramref name="v"/> meets a sphere of <paramref name="radiusM"/>; the point under it when it misses.</summary>
    public static Vector3 StraightDown(Vector3 p, Vector3 v, double radiusM)
    {
        double speed = v.Length();
        if (p.Length() <= radiusM || !(speed > 0))
            return Vector3.Normalise(p) * radiusM;
        var d = v / speed;
        double b = Vector3.Dot(p, d), c = p.Length() * p.Length() - radiusM * radiusM;
        double disc = b * b - c;
        if (disc < 0 || b > 0)
            return Vector3.Normalise(p + d * Math.Max(0, -b)) * radiusM;
        return p + d * (-b - Math.Sqrt(disc));
    }

    /// <summary>Where the curved fall through the air (<see cref="Ground.Air"/>) from <paramref name="top"/> at <paramref name="v"/> comes down: that far round the body along its heading.</summary>
    static Vector3 AirDown(Vector3 top, Vector3 v, Ground g)
    {
        var up = Vector3.Normalise(top);
        var flat = v - up * Vector3.Dot(v, up);
        double speed = v.Length();
        if (!(flat.Length() > 1e-9) || !(speed > 0))
            return up * g.RadiusM;
        double angle = Math.Asin(Math.Clamp(-Vector3.Dot(up, v) / speed, -1, 1)) * 180 / Math.PI;
        double phi = g.Air!.DownrangeM(speed, angle) / g.RadiusM;
        return (up * Math.Cos(phi) + Vector3.Normalise(flat) * Math.Sin(phi)) * g.RadiusM;
    }

    /// <summary>
    /// The fall from <paramref name="p"/>, <paramref name="v"/> (RK4 in the body's point-mass gravity), braking by the rule of
    /// <see cref="BrakeNow"/> (or already, <paramref name="braking"/>) with <paramref name="brakeDvMs"/>, until it reaches the top of
    /// the air; then straight down to the ground. A path that passes its lowest point above the air stays up (not
    /// <see cref="Fall.ComesDown"/>).
    /// </summary>
    public static Fall Predict(Vector3 p, Vector3 v, Ground g, Motor m, double massKg, double brakeDvMs, bool braking = false)
    {
        double r0 = p.Length();
        double dvLeft = Math.Max(0, brakeDvMs), mass = massKg, t = 0;
        Fall Down(Vector3 top, Vector3 vel, double time)
        {
            var ground = g.Air != null && g.TopM > 0 ? AirDown(top, vel, g) : StraightDown(top, vel, g.RadiusM);
            return new Fall(true, ground, top, vel, time, (ground - g.Site).Length(), dvLeft);
        }
        if (r0 <= g.TopR)
            return Down(p, v, 0);
        bool wentDown = false;
        while (t < MaxFlightS)
        {
            double r = p.Length();
            if (r > 10 * r0)
                break;
            // Past its lowest point without coming down (thrust against the path cannot turn it down again): it stays up.
            double radial = Vector3.Dot(p, v);
            if (radial < 0)
                wentDown = true;
            else if (wentDown && radial > 0)
                break;
            if (!braking && dvLeft > 0 && BrakeAmount(p, v, g, dvLeft) is var amount && amount > 0 && BrakeNow(p, v, g, m, mass, amount))
                braking = true;
            // It brakes until it would come into the air at the speed it brakes to (Ground.BrakeToMs), or its brake is spent.
            bool thrusting = braking && dvLeft > 0 && m.ThrustN > 0 && mass > 0 && TopSpeed(p, v, g) > g.BrakeToMs;
            double acc = thrusting ? m.ThrustN / mass : 0;
            double h = Math.Clamp(0.02 * (r - g.TopR) / Math.Max(v.Length(), 1), 0.01, thrusting ? 1 : 5);
            if (thrusting)
                h = Math.Max(0.01, Math.Min(h, dvLeft / acc));
            Vector3 A(Vector3 x, Vector3 u)
            {
                double rr = x.Length();
                var a = x * (-g.Mu / (rr * rr * rr));
                double us = u.Length();
                return acc > 0 && us > 0 ? a - u * (acc / us) : a;
            }
            var k1v = A(p, v);
            var k1p = v;
            var k2v = A(p + k1p * (h / 2), v + k1v * (h / 2));
            var k2p = v + k1v * (h / 2);
            var k3v = A(p + k2p * (h / 2), v + k2v * (h / 2));
            var k3p = v + k2v * (h / 2);
            var k4v = A(p + k3p * h, v + k3v * h);
            var k4p = v + k3v * h;
            var np = p + (k1p + k2p * 2 + k3p * 2 + k4p) * (h / 6);
            var nv = v + (k1v + k2v * 2 + k3v * 2 + k4v) * (h / 6);
            if (thrusting)
            {
                double used = acc * h;
                dvLeft = Math.Max(0, dvLeft - used);
                mass *= Math.Exp(-used / m.ExhaustMs);
            }
            double nr = np.Length();
            if (nr <= g.TopR)
            {
                double u = (r - g.TopR) / Math.Max(r - nr, 1e-12);
                return Down(p + (np - p) * u, v + (nv - v) * u, t + h * u);
            }
            p = np;
            v = nv;
            t += h;
        }
        return new Fall(false, Vector3.Zero, Vector3.Zero, Vector3.Zero, t, double.PositiveInfinity, dvLeft);
    }

    /// <summary>The site's east and north on the ground, for a miss as two numbers.</summary>
    static (Vector3 E, Vector3 N) SiteFrame(Ground g)
    {
        var up = Vector3.Normalise(g.Site);
        var e = Vector3.Cross(new Vector3(0, 0, 1), up);
        e = e.Length() > 1e-9 ? Vector3.Normalise(e) : new Vector3(1, 0, 0);
        return (e, Vector3.Cross(up, e));
    }

    static (double X, double Y) Off(Fall f, Ground g)
    {
        var (e, n) = SiteFrame(g);
        var d = f.GroundPoint - g.Site;
        return (Vector3.Dot(d, e), Vector3.Dot(d, n));
    }

    /// <summary>Along its path, and across it (the orbit's normal).</summary>
    static (Vector3 Along, Vector3 Across) Axes(Vector3 p, Vector3 v)
    {
        var along = Vector3.Normalise(v);
        var h = Vector3.Cross(p, v);
        var across = h.Length() > 1e-9 ? Vector3.Normalise(h) : Vector3.Cross(along, Vector3.Normalise(p));
        return (along, across);
    }

    /// <summary>
    /// Newton's method on a burn <c>a</c> along the path and <c>c</c> across it, from (<paramref name="a"/>, <paramref name="c"/>),
    /// for the fall to come down on the site; the brake is <paramref name="brakeOf"/> of the burn's size. At most
    /// <paramref name="iterations"/> steps, each halved while it makes the miss worse. Returns the best burn and its fall.
    /// </summary>
    static (Vector3 DeltaV, Fall Fall) Solve(Vector3 p, Vector3 v, Ground g, Motor m, double massKg, Func<double, double> brakeOf, double a, double c, int iterations,
        bool braking = false, double goodEnoughM = CorrectAboveM / 3)
    {
        var (along, across) = Axes(p, v);
        Fall Try(double x, double y)
        {
            var dv = along * x + across * y;
            return Predict(p, v + dv, g, m, massKg, brakeOf(dv.Length()), braking);
        }
        var here = Try(a, c);
        double probe = Math.Clamp(goodEnoughM / 10, 0.05, 5);
        for (int i = 0; i < iterations && here.ComesDown && here.MissM > goodEnoughM; i++)
        {
            var fa = Try(a + probe, c);
            var fc = Try(a, c + probe);
            if (!fa.ComesDown || !fc.ComesDown)
                break;
            var (x0, y0) = Off(here, g);
            var (xa, ya) = Off(fa, g);
            var (xc, yc) = Off(fc, g);
            double j11 = (xa - x0) / probe, j21 = (ya - y0) / probe, j12 = (xc - x0) / probe, j22 = (yc - y0) / probe;
            double det = j11 * j22 - j12 * j21;
            if (!(Math.Abs(det) > 1e-12))
                break;
            double sa = -(j22 * x0 - j12 * y0) / det, sc = -(-j21 * x0 + j11 * y0) / det;
            bool better = false;
            for (int half = 0; half < 8; half++, sa /= 2, sc /= 2)
            {
                var next = Try(a + sa, c + sc);
                if (next.ComesDown && next.MissM < here.MissM)
                {
                    a += sa;
                    c += sc;
                    here = next;
                    better = true;
                    break;
                }
            }
            if (!better)
                break;
        }
        return (along * a + across * c, here);
    }

    /// <summary>
    /// The burn that brings the path from <paramref name="p"/>, <paramref name="v"/> down on the site with the brake it then has
    /// (<paramref name="dvLeftMs"/> less the burn); none when it already comes down within <see cref="CorrectAboveM"/>, or when the
    /// correction would take more than half of what is left. <paramref name="braking"/>: it is braking already, so the rest brakes
    /// (<see cref="BrakeDv"/>). <paramref name="terminal"/>: the brake is done; it may use all that is left, and nothing brakes.
    /// </summary>
    public static Vector3 Correction(Vector3 p, Vector3 v, Ground g, Motor m, double massKg, double dvLeftMs, out Fall fall, bool braking = false,
        bool terminal = false, bool fineAim = false)
    {
        // The brake still to come: none once only the terminal reserve is left.
        double Brake(double used) => terminal ? 0 : BrakeDv(dvLeftMs - used);
        double share = terminal ? 1 : 0.5;
        // fineAim: aim as closely as the terminal reserve does, but keep the brake that is still to come.
        double within = terminal || fineAim ? TerminalAimM : CorrectAboveM;
        fall = Predict(p, v, g, m, massKg, Brake(0), braking);
        if (fall.ComesDown && fall.MissM <= within)
            return Vector3.Zero;
        double a0 = 0;
        if (!fall.ComesDown)
        {
            // Not coming down at all: start from the smallest retro burn that brings it down.
            for (a0 = -PlanStepMs; a0 > -dvLeftMs / 2; a0 -= PlanStepMs)
                if (Predict(p, v + Vector3.Normalise(v) * a0, g, m, massKg, Brake(-a0), braking).ComesDown)
                    break;
        }
        var (dv, solved) = Solve(p, v, g, m, massKg, Brake, a0, 0, 4, braking, within / 3);
        if (!solved.ComesDown || dv.Length() > dvLeftMs * share || (fall.ComesDown && solved.MissM >= fall.MissM))
            return Vector3.Zero;
        fall = solved;
        return dv;
    }

    /// <summary>How far round the body the fall comes down past the site, along the path's direction of travel, radians (negative: short of it).</summary>
    static double AngleAhead(Fall f, Ground g, Vector3 normal)
    {
        var site = Vector3.Normalise(g.Site);
        var down = Vector3.Normalise(f.GroundPoint);
        return Math.Atan2(Vector3.Dot(Vector3.Cross(site, down), normal), Vector3.Dot(site, down));
    }

    /// <summary>
    /// The launch from <paramref name="p"/>, <paramref name="v"/> (the launcher's state) of a missile of <paramref name="wetMassKg"/>
    /// with <paramref name="budgetMs"/> of Δv and a launch kick of <paramref name="kickMs"/> along the burn. A retro burn along the path
    /// brings it down; the more it burns, the shorter it comes down, and what the engine has not burned is the brake. The smallest
    /// burn that brings it into the air at <see cref="MinEntryAngleDeg"/> (bisected) and the largest it may (all but
    /// <see cref="ReserveShare"/>) must come down either side of the site, else there is no plan (a few predictions: cheap enough for
    /// the fire control to ask every second). Between them the burn is bisected on where it comes down along the path, then refined along and across it by
    /// <see cref="Solve"/>; the plan holds when it comes down within <see cref="HitRadiusM"/> / 4.
    /// </summary>
    public static LaunchPlan? Plan(Vector3 p, Vector3 v, Ground g, Motor m, double wetMassKg, double budgetMs, double kickMs)
    {
        if (!(budgetMs > 0) || !(m.ThrustN > 0) || !(m.ExhaustMs > 0) || !(v.Length() > 0))
            return null;
        double EngineDv(double size) => Math.Abs(size - kickMs);
        double BrakeOf(double size) => BrakeDv(budgetMs - EngineDv(size));
        var along = Vector3.Normalise(v);
        var normal = Vector3.Normalise(Vector3.Cross(p, v));
        Fall Retro(double a) => Predict(p, v + along * a, g, m, wetMassKg, BrakeOf(Math.Abs(a)));

        double most = -budgetMs * (1 - ReserveShare);
        var far = Retro(most);
        double farAhead = AngleAhead(far, g, normal);
        if (!far.ComesDown || far.EntryAngleDeg < MinEntryAngleDeg || farAhead > 0)
            return null; // even its largest burn comes down past the site (too close), or too flat
        if (farAhead < -Math.PI / 2)
            return null; // a quarter of the way round the body or more beyond where it can come down: far too far
        bool Steep(Fall f) => f.ComesDown && f.EntryAngleDeg >= MinEntryAngleDeg;
        double least = 0, steep = most;
        Fall near = Retro(least);
        if (!Steep(near))
        {
            for (int i = 0; i < 14 && least - steep > PlanStepMs / 10; i++)
            {
                double mid = (least + steep) / 2;
                if (Steep(Retro(mid)))
                    steep = mid;
                else
                    least = mid;
            }
            least = steep;
            near = Retro(least);
        }
        if (!Steep(near) || AngleAhead(near, g, normal) < 0)
            return null; // even its smallest steep enough burn comes down short of it: too far

        double lo = least, hi = most;
        for (int i = 0; i < 30 && lo - hi > 0.5; i++)
        {
            double mid = (lo + hi) / 2;
            var f = Retro(mid);
            if (f.ComesDown && AngleAhead(f, g, normal) > 0)
                lo = mid;
            else
                hi = mid;
        }
        var (dv, fall) = Solve(p, v, g, m, wetMassKg, BrakeOf, (lo + hi) / 2, 0, 15);
        if (!fall.ComesDown || fall.MissM > HitRadiusM / 4 || EngineDv(dv.Length()) > budgetMs * (1 - ReserveShare)
            || fall.EntryAngleDeg < MinEntryAngleDeg * 0.9)
            return null;
        return new LaunchPlan(dv, fall, BrakeOf(dv.Length()));
    }

    /// <summary>The body and site of <paramref name="colony"/> as <see cref="Ground"/> (from a strike's geometry), with the fall of <paramref name="design"/> through its air.</summary>
    public static Ground GroundOf(GroundStrike.StrikeGeometry g, OrdnanceDesign design, ModDataStore? data)
        => new(g.Mu, g.BodyRadiusM, EntryAir.Of(g.Body)?.TopM ?? 0, g.Up * g.BodyRadiusM)
        {
            Air = AirPath.For(design, g.Body, data),
            Spin = Galaxy.BodyOrientation.InertialSpin(g.Body, g.Body.StarSysDateTime),
        };

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Game, System.Collections.Concurrent.ConcurrentDictionary<(int, int, string, DateTime?), (DateTime At, LaunchPlan? Plan)>> PlansByGame = new();

    /// <summary>
    /// The launch plan for a missile of <paramref name="design"/> from <paramref name="launcher"/> at <paramref name="colony"/> with a
    /// launch kick of <paramref name="kickMs"/>; null when the design has no ground attack guidance or no engine it can relight, the
    /// launcher does not orbit the colony's body, or nothing it can afford brings it down there. A burn now (<see cref="Plan"/>) when one
    /// holds; else launch now and burn later (<see cref="PlanLater"/>). <paramref name="strikeAt"/> (the fire control's strike time; null:
    /// as soon as it can): launch now, coasting until the burn that brings it into the air at that time or the first after it.
    /// The fire control asks every second and launches on the same tick, so a plan is kept for its tick, and a launcher with no coast
    /// plan asks again only after <see cref="NoPlanRetryS"/>.
    /// </summary>
    public static LaunchPlan? PlanFor(Entity launcher, Entity colony, OrdnanceDesign design, double kickMs, DateTime? strikeAt = null)
    {
        if (!CanAttackGround(design) || !GroundStrike.IsGroundTarget(colony))
            return null;
        GroundStrike.TryGetGeometry(launcher, colony, out var geometry, out var block);
        if (block is GroundStrike.StrikeBlock.NotInOrbit or GroundStrike.StrikeBlock.TooHigh)
            return null;
        DateTime now = launcher.StarSysDateTime;
        var plans = PlansByGame.GetOrCreateValue(launcher.Manager!.Game);
        var key = (launcher.Id, colony.Id, design.UniqueID, strikeAt);
        if (plans.TryGetValue(key, out var kept) && kept.At == now)
            return kept.Plan;
        var motor = new Motor(design.ExaustVelocity * design.BurnRate, design.ExaustVelocity);
        var data = launcher.Manager?.Game.StartingGameData;
        var ground = GroundOf(geometry, design, data) with { BrakeToMs = BrakeToMsFor(design, geometry.Body, data) };
        if (Colonies.ColonySites.RelativePositionAt(colony, now) is { } site)
            ground = ground with { Site = site };
        double notBefore = strikeAt is { } at ? (at - now).TotalSeconds : 0;
        LaunchPlan? plan = notBefore <= 0
            ? PlanOnto(geometry.ShooterOffset, geometry.ShooterVelocity, ground, motor, design.WetMass, design.DeltaV_ms, kickMs)
            : null;
        if (plan == null)
        {
            // No burn now: a coast plan, unless one was looked for in vain a moment ago.
            if (kept.At != default && kept.Plan == null && (now - kept.At).TotalSeconds is >= 0 and < NoPlanRetryS)
                return null;
            plan = PlanLater(geometry.ShooterOffset, geometry.ShooterVelocity, ground, motor, design.WetMass, design.DeltaV_ms, kickMs, notBefore);
        }
        plans[key] = (now, plan);
        return plan;
    }

    /// <summary>
    /// How far a missile of <paramref name="design"/> fired from <paramref name="launcher"/> lands from where its guidance brings it,
    /// m, along each ground axis (strike follow-ups 2, item 4): its suite's <see cref="ElectronicsSuite.GroundAttackAccuracy_m"/>
    /// (inertial unit, guidance tech and seeker, from the data) × <see cref="CrewAccuracyFactor"/>. It joins the guidance's own final
    /// miss in the landing spread.
    /// </summary>
    public static double AccuracyM(OrdnanceDesign design, Entity? launcher)
        => (ElectronicsSuite.Of(design.Components)?.GroundAttackAccuracy_m ?? 0) * CrewAccuracyFactor(launcher);

    /// <summary>
    /// The hook for the launching ship's people (an officer's targeting skill, later): a multiplier on <see cref="AccuracyM"/>, under 1
    /// for better. 1 for now: no skill is modelled yet.
    /// </summary>
    public static double CrewAccuracyFactor(Entity? launcher) => 1;

    /// <summary>The landing spread of a missile whose guidance came down <paramref name="missM"/> off with <paramref name="accuracyM"/>, m: the two together.</summary>
    public static double SpreadM(double missM, double accuracyM) => Math.Max(1, Math.Sqrt(missM * missM + accuracyM * accuracyM));

    /// <summary>The design has ground attack guidance and an engine it can shut off and relight.</summary>
    public static bool CanAttackGround(OrdnanceDesign design)
        => ElectronicsSuite.Of(design.Components)?.GroundAttack == true
           && design.Components.Any(c => c.design.TryGetAttribute<NewtonionThrustAtb>(out var engine) && engine.CanThrottle);
}
