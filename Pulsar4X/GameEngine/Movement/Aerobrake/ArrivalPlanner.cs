using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Movement;

/// <summary>The ways a ship can stop at a body. Saved by number: append only.</summary>
public enum ArrivalStrategy
{
    /// <summary>The engines make the whole capture burn.</summary>
    EnginesOnly,
    /// <summary>One pass through the air brings the far end of the orbit down to the parking orbit.</summary>
    SinglePass,
    /// <summary>The air captures the ship, and more passes lower the orbit bit by bit.</summary>
    MultiPass,
    /// <summary>A burn at the lowest point of the pass, where it is worth most, on top of the drag.</summary>
    OberthPass,
    /// <summary>A shallow pass well under the hull's limit; the engines finish the job as the ship leaves the air.</summary>
    EarlyExit,
}

/// <summary>One way of arriving and what it takes. <paramref name="Reason"/> says why an unfeasible one is.</summary>
public sealed record ArrivalOption(ArrivalStrategy Strategy, bool Feasible, string Reason = "")
{
    public double DeltaVMs { get; init; }
    public double TimeS { get; init; }
    /// <summary>Passes through the air.</summary>
    public int Passes { get; init; }
    /// <summary>The hottest pass's peak heat flux over what the hull stands, 0..1.</summary>
    public double HeatShare { get; init; }
    /// <summary>The share of the hull's heat limit the passes are held under.</summary>
    public double ShareLimit { get; init; }
    /// <summary>The first pass's periapsis as aimed at from outside the air, m from the body's middle.</summary>
    public double PeriapsisM { get; init; }
    /// <summary>The burn at the first pass's lowest point, m/s.</summary>
    public double BurnMs { get; init; }
    /// <summary>The apoapsis the burn on the way out of an <see cref="ArrivalStrategy.EarlyExit"/> leaves, m.</summary>
    public double ExitApoM { get; init; }
    /// <summary>What it costs in the captain's eyes (<see cref="ArrivalWeights"/>); the lowest is chosen.</summary>
    public double Score { get; init; }
}

/// <summary>
/// How a captain weighs an arrival (<see cref="AgentDB"/>). <paramref name="PerMs"/>: a m/s of Δv. <paramref name="PerDay"/>: a day,
/// in m/s. <paramref name="Risk"/>: going through the air at all. <paramref name="HeatShare"/>: the most of the hull's heat limit a pass
/// may use.
/// </summary>
public readonly record struct ArrivalWeights(double PerMs, double PerDay, double Risk, double HeatShare)
{
    /// <summary>A ship with no captain: every trait at 1.</summary>
    public static readonly ArrivalWeights Neutral = Of(1, 1, 1);

    /// <summary>
    /// Greed counts the propellant. Nobody has a trait for haste, so it is the inverse of caution: a careful captain waits. Boldness
    /// is aggression over caution; it takes a pass closer to the limit, never past it. Risk goes with the square of caution, so that a
    /// careful captain keeps to the engines although they also mind the wait less.
    /// </summary>
    public static ArrivalWeights Of(double greed, double caution, double aggression)
    {
        greed = Math.Clamp(greed, 0.25, 4);
        caution = Math.Clamp(caution, 0.25, 4);
        aggression = Math.Clamp(aggression, 0.25, 4);
        return new ArrivalWeights(greed, 100 / caution, caution * caution, Math.Clamp(0.8 * Math.Sqrt(aggression / caution), 0.5, 0.98));
    }

    public static ArrivalWeights Of(Entity ship)
        => CommanderSkills.TryGetCommander(ship, out var captain, out _) && captain.TryGetDataBlob<AgentDB>(out var agent)
            ? Of(agent.Greed, agent.Caution, agent.Aggression)
            : Neutral;
}

/// <summary>
/// An arrival to be planned: where the ship is and how it moves (in the plane of its path), the air, the ship, the parking orbit wanted
/// and the furthest apoapsis that still counts as captured. <paramref name="FreeAim"/>: the periapsis can still be chosen for nothing
/// (a warp that has not been plotted yet).
/// </summary>
public sealed record ArrivalCase(DragAir Air, DragCraft Craft, double RadiusM, double UpMs, double AlongMs, double ParkM, double FarthestM,
    double BudgetMs, double AccelerationMs2, bool FreeAim = false)
{
    public double EnergyJkg => DragArc.Energy(Air.Mu, RadiusM, UpMs, AlongMs);

    /// <summary>The case of <paramref name="ship"/> at <paramref name="pos"/>, <paramref name="vel"/> about <paramref name="parent"/>; null
    /// where no pass can be flown (no air, no hull to speak of, or a parking orbit inside the air). <paramref name="parkM"/> 0: the low orbit.</summary>
    public static ArrivalCase? Of(Entity ship, Entity parent, Vector3 pos, Vector3 vel, double parkM = 0, bool freeAim = false)
    {
        if (EntryAir.Of(parent) is not { } entryAir
            || !parent.TryGetDataBlob<MassVolumeDB>(out var body) || !ship.TryGetDataBlob<MassVolumeDB>(out var mass)
            || !ship.TryGetDataBlob<ShipInfoDB>(out var info) || info.Design is not { } design)
            return null;
        var data = ship.Manager.Game.StartingGameData;
        var hull = design.GetOrCreateLayout(data).ArmorOutlineM.Bounds;
        double area = hull.Length * hull.Width;
        double cap = AerobrakeHeatLimit.Of(design, data);
        double radius = pos.Length();
        if (!(area > 0) || !(cap > 0) || !(radius > body.RadiusInM) || !double.IsFinite(vel.Length()))
            return null;

        var air = new DragAir(OrbitMath.SGP(parent, ship), body.RadiusInM, entryAir.SurfaceDensityKgM3, entryAir.ScaleHeightM);
        // The low orbit of a small body with deep air (Titan) is still in it: park above the air there.
        if (!(parkM > 0))
            parkM = Math.Max(OrbitMath.LowOrbitRadius(parent), air.TopRadiusM * 1.02);
        double farthest = OrbitMath.SoiCaptureFraction * parent.GetSOI_m();
        if (parkM <= air.TopRadiusM || !(farthest > parkM))
            return null;

        ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust);
        double up = Vector3.Dot(pos, vel) / radius;
        // Belly first: the drag area is the hull seen from above.
        var craft = new DragCraft(mass.MassTotal / (AtmosphericEntry.DragCoefficient * area), cap, ShipSupports.DesignLoadG);
        return new ArrivalCase(air, craft, radius, up, Math.Sqrt(Math.Max(0, vel.Length() * vel.Length() - up * up)), parkM, farthest,
            thrust?.DeltaV ?? 0, (thrust?.ThrustInNewtons ?? 0) / mass.MassTotal, freeAim);
    }
}

/// <summary>
/// Works out the ways a ship can stop at a body (<see cref="ArrivalStrategy"/>) and picks one by what its captain cares about. No pass
/// it offers goes over the hull's heat limit (<see cref="AerobrakeHeatLimit"/>) or its load limit (<see cref="ShipSupports.DesignLoadG"/>).
/// </summary>
public static class ArrivalPlanner
{
    /// <summary>An apoapsis within this of the parking orbit is there.</summary>
    public const double ParkTolerance = 0.02;
    /// <summary>How much of the captain's own heat limit an early exit uses.</summary>
    public const double EarlyExitShare = 0.6;
    const int MaxPasses = 300;
    const double MaxDays = 400;
    /// <summary>A pass that sheds less than this is not worth calling a brake, m/s.</summary>
    const double LeastDragMs = 20;

    public static ArrivalOption Choose(ArrivalCase c, ArrivalWeights w)
    {
        var options = Evaluate(c, w);
        return options.Where(o => o.Feasible).MinBy(o => o.Score) ?? options[0];
    }

    /// <summary>All five strategies, <see cref="ArrivalStrategy.EnginesOnly"/> first.</summary>
    public static List<ArrivalOption> Evaluate(ArrivalCase c, ArrivalWeights w) => new()
    {
        EnginesOnly(c, w),
        SinglePass(c, w),
        Campaign(c, w, ArrivalStrategy.MultiPass, 0, 2),
        OberthPass(c, w),
        EarlyExit(c, w),
    };

    static ArrivalOption No(ArrivalStrategy strategy, string reason) => new(strategy, false, reason);

    static ArrivalOption Priced(ArrivalCase c, ArrivalWeights w, ArrivalOption option)
    {
        double air = option.Passes == 0 ? 0 : w.Risk * (100 + 100 * option.HeatShare + 3 * Math.Min(option.Passes, 50));
        option = option with { Score = option.DeltaVMs * w.PerMs + option.TimeS / 86400 * w.PerDay + air };
        return option.DeltaVMs <= c.BudgetMs ? option
            : option with { Feasible = false, Reason = $"needs {option.DeltaVMs:N0} m/s Δv, have {c.BudgetMs:N0} m/s" };
    }

    static ArrivalOption EnginesOnly(ArrivalCase c, ArrivalWeights w)
    {
        double mu = c.Air.Mu, energy = c.EnergyJkg;
        double peri = DragArc.Apsides(mu, c.RadiusM, c.UpMs, c.AlongMs).Peri;
        // At the periapsis, or on the way in where the path crosses the parking orbit, or here when already below it.
        double at = c.UpMs < 0 ? Math.Min(c.RadiusM, Math.Max(peri, c.ParkM)) : c.RadiusM;
        double along = c.RadiusM * c.AlongMs / at;
        double up2 = Math.Max(0, 2 * (energy + mu / at) - along * along);
        double burn = Math.Sqrt(up2 + Math.Pow(along - Math.Sqrt(mu / at), 2));
        double time = at < c.RadiusM ? DragArc.TimeFromPeriapsis(mu, energy, peri, c.RadiusM) - DragArc.TimeFromPeriapsis(mu, energy, peri, at) : 0;
        return Priced(c, w, new ArrivalOption(ArrivalStrategy.EnginesOnly, true) { DeltaVMs = burn, TimeS = time });
    }

    static ArrivalOption SinglePass(ArrivalCase c, ArrivalWeights w)
    {
        if (!TryFirstPass(c, w.HeatShare, 0, out var first))
            return No(ArrivalStrategy.SinglePass, "no safe way through the air");
        return first.Apo > c.ParkM * (1 + ParkTolerance)
            ? No(ArrivalStrategy.SinglePass, "one safe pass does not shed enough")
            : Finished(c, w, ArrivalStrategy.SinglePass, first, w.HeatShare, 0);
    }

    static ArrivalOption OberthPass(ArrivalCase c, ArrivalWeights w)
    {
        const ArrivalStrategy strategy = ArrivalStrategy.OberthPass;
        if (!TryFirstPass(c, w.HeatShare, 0, out var dragOnly))
            return No(strategy, "no safe way through the air");
        if (ShedMs(c, dragOnly) < LeastDragMs)
            return No(strategy, "a safe pass sheds next to nothing");
        ArrivalOption? best = null;
        // Burn enough for the parking orbit at once, or for a longer orbit the air then brings down.
        foreach (double apo in new[] { c.ParkM, 4 * c.ParkM, 20 * c.ParkM, 0.8 * c.FarthestM })
        {
            if (apo > c.FarthestM || dragOnly.Apo <= apo * (1 + ParkTolerance))
                continue;
            double low = 0, high = 2 * Math.Sqrt(2 * (c.EnergyJkg + c.Air.Mu / dragOnly.Peri));
            for (int i = 0; i < 20; i++)
            {
                double mid = (low + high) / 2;
                var pass = DragArc.Fly(c.Air, c.Craft.BallisticKgM2, DragArc.Entry(c.Air, c.EnergyJkg, dragOnly.Peri), mid);
                if (pass.Exits && DragArc.ApoapsisOf(c.Air, pass) > apo)
                    low = mid;
                else
                    high = mid;
            }
            // The burn has to be over while the ship is still low: half the pass at most.
            if (!(c.AccelerationMs2 > 0) || low / c.AccelerationMs2 > dragOnly.Pass.End.TimeS / 2)
                continue;
            var option = Campaign(c, w, strategy, low, 1, best?.Score ?? double.PositiveInfinity);
            if (option.Feasible && (best == null || option.Score < best.Score))
                best = option;
        }
        return best ?? No(strategy, "no burn that fits the pass and the tank");
    }

    static ArrivalOption EarlyExit(ArrivalCase c, ArrivalWeights w)
    {
        const ArrivalStrategy strategy = ArrivalStrategy.EarlyExit;
        double share = w.HeatShare * EarlyExitShare;
        if (!TryFirstPass(c, share, 0, out var first))
            return No(strategy, "no safe way through the air");
        if (ShedMs(c, first) < LeastDragMs)
            return No(strategy, "a shallow pass sheds next to nothing");
        var end = first.Pass.End;
        double speed = Math.Sqrt(end.UpMs * end.UpMs + end.AlongMs * end.AlongMs);
        ArrivalOption? best = null;
        // The ship is climbing as it leaves: a burn that takes the far end low also sinks the near end, which costs to put right. A
        // longer orbit is cheaper and slower.
        foreach (double wanted in new[] { c.ParkM, 2 * c.ParkM, 4 * c.ParkM, 10 * c.ParkM, 20 * c.ParkM, 0.8 * c.FarthestM })
        {
            if (wanted > c.FarthestM)
                continue;
            double burn = ExitBurnMs(c.Air.Mu, end.RadiusM, end.UpMs, end.AlongMs, wanted);
            double keep = (speed - burn) / speed;
            var (peri, apo) = DragArc.Apsides(c.Air.Mu, end.RadiusM, end.UpMs * keep, end.AlongMs * keep);
            var option = Finished(c, w, strategy, first with { Apo = apo, ExitPeri = peri, DeltaVMs = first.DeltaVMs + burn }, share, 0) with { ExitApoM = wanted };
            if (best == null || (option.Feasible, -option.Score).CompareTo((best.Feasible, -best.Score)) > 0)
                best = option;
        }
        return best ?? No(strategy, "no room for an orbit");
    }

    /// <summary>
    /// The burn against the path that leaves its apoapsis at <paramref name="apo"/>, m/s; 0 when it is no higher already.
    /// </summary>
    public static double ExitBurnMs(double mu, double radius, double up, double along, double apo)
    {
        if (DragArc.Apsides(mu, radius, up, along).Apo <= apo)
            return 0;
        double low = 0, high = 1;
        for (int i = 0; i < 40; i++)
        {
            double keep = (low + high) / 2;
            if (DragArc.Apsides(mu, radius, up * keep, along * keep).Apo <= apo)
                low = keep;
            else
                high = keep;
        }
        return (1 - low) * Math.Sqrt(up * up + along * along);
    }

    /// <summary>A first pass: its aim, the flight, the orbit it leaves in, and the Δv (trim and burn) and time to its end.</summary>
    readonly record struct FirstPass(double Peri, DragPass Pass, double Apo, double ExitPeri, double DeltaVMs, double TimeS);

    static bool TryFirstPass(ArrivalCase c, double share, double burn, out FirstPass first)
    {
        first = default;
        // A path already leaving, or one that has no way down to the air left, has no pass.
        if (c.UpMs > 0 && c.EnergyJkg >= 0 && !c.FreeAim)
            return false;
        var craft = c.Craft with { HeatFluxCapWm2 = c.Craft.HeatFluxCapWm2 * share };
        if (!DragArc.TryCorridor(c.Air, craft, c.EnergyJkg, c.ParkM, burn, out double peri, out var pass))
            return false;
        double mu = c.Air.Mu, energy = c.EnergyJkg;
        double trim = c.FreeAim ? 0 : TrimMs(mu, c.RadiusM, c.UpMs, c.AlongMs, peri);
        double top = c.Air.TopRadiusM;
        double toPeri = DragArc.TimeFromPeriapsis(mu, energy, peri, c.RadiusM);
        if (c.UpMs > 0 && energy < 0)
        {
            var (low, high) = DragArc.Apsides(mu, c.RadiusM, c.UpMs, c.AlongMs);
            toPeri = DragArc.Period(mu, low, high) - toPeri;
        }
        var end = pass.End;
        var exit = DragArc.Apsides(mu, end.RadiusM, end.UpMs, end.AlongMs);
        first = new FirstPass(peri, pass, exit.Apo, exit.Peri, trim + burn,
            Math.Max(0, toPeri - DragArc.TimeFromPeriapsis(mu, energy, peri, top)) + end.TimeS);
        return true;
    }

    /// <summary>The burn along the ground that moves the periapsis to <paramref name="peri"/>, m/s.</summary>
    public static double TrimMs(double mu, double radius, double up, double along, double peri)
        => Math.Abs(DragArc.AlongForPeriapsis(mu, radius, up, peri) - along);

    // What the pass alone took off, as speed at the top of the air.
    static double ShedMs(ArrivalCase c, FirstPass first)
    {
        double before = Math.Sqrt(2 * (c.EnergyJkg + c.Air.Mu / c.Air.TopRadiusM));
        var end = first.Pass.End;
        return before - Math.Sqrt(2 * (DragArc.Energy(c.Air.Mu, end.RadiusM, end.UpMs, end.AlongMs) + c.Air.Mu / c.Air.TopRadiusM));
    }

    // From the orbit a pass left: out to the apoapsis, a burn there to bring the other end to the parking orbit, and one there to round it off.
    static (double DeltaVMs, double TimeS) Finish(ArrivalCase c, double peri, double apo)
    {
        double mu = c.Air.Mu;
        double raise = Math.Abs(DragArc.SpeedAtApsis(mu, apo, c.ParkM) - DragArc.SpeedAtApsis(mu, apo, peri));
        double round = Math.Abs(DragArc.SpeedAtApsis(mu, c.ParkM, apo) - Math.Sqrt(mu / c.ParkM));
        return (raise + round, (DragArc.Period(mu, peri, apo) + DragArc.Period(mu, c.ParkM, apo)) / 2);
    }

    static ArrivalOption Finished(ArrivalCase c, ArrivalWeights w, ArrivalStrategy strategy, FirstPass first, double share, double burn)
    {
        var finish = Finish(c, first.ExitPeri, first.Apo);
        return Priced(c, w, new ArrivalOption(strategy, true)
        {
            DeltaVMs = first.DeltaVMs + finish.DeltaVMs,
            TimeS = first.TimeS + finish.TimeS,
            Passes = 1,
            HeatShare = first.Pass.PeakFluxWm2 / c.Craft.HeatFluxCapWm2,
            ShareLimit = share,
            PeriapsisM = first.Peri,
            BurnMs = burn,
        });
    }

    /// <summary>
    /// A first pass (with a burn of <paramref name="burn"/> at its lowest point) and as many more as pay: after each the orbit is
    /// priced as if the engines finished it there, and the cheapest place to stop is the answer. Between passes a burn at the apoapsis
    /// keeps the next one in its corridor. It gives up once the passes alone cost more than <paramref name="beat"/>.
    /// </summary>
    static ArrivalOption Campaign(ArrivalCase c, ArrivalWeights w, ArrivalStrategy strategy, double burn, int leastPasses, double beat = double.PositiveInfinity)
    {
        if (!TryFirstPass(c, w.HeatShare, burn, out var state))
            return No(strategy, "no safe way through the air");
        if (state.Apo > c.FarthestM)
            return No(strategy, "one safe pass does not capture the ship");
        var craft = c.Craft with { HeatFluxCapWm2 = c.Craft.HeatFluxCapWm2 * w.HeatShare };
        double mu = c.Air.Mu, hottest = state.Pass.PeakFluxWm2;
        ArrivalOption? best = null;
        for (int n = 1; ; n++)
        {
            if (n >= leastPasses)
            {
                var option = Finished(c, w, strategy, state, w.HeatShare, burn) with { Passes = n, HeatShare = hottest / c.Craft.HeatFluxCapWm2, PeriapsisM = 0 };
                option = Priced(c, w, option);
                if (best == null || (option.Feasible, -option.Score).CompareTo((best.Feasible, -best.Score)) > 0)
                    best = option;
            }
            if (state.Apo <= c.ParkM * (1 + ParkTolerance) || n >= MaxPasses || state.TimeS > MaxDays * 86400)
                break;
            // Δv and time only grow from here, so more passes cannot win any more.
            if (state.DeltaVMs * w.PerMs + state.TimeS / 86400 * w.PerDay > Math.Min(beat, best is { Feasible: true } ? best.Score : double.PositiveInfinity))
                break;
            double energy = -mu / (state.Apo + state.ExitPeri);
            if (!DragArc.TryCorridor(c.Air, craft, energy, c.ParkM, 0, out double peri, out var pass, state.Peri))
                break;
            var end = pass.End;
            var exit = DragArc.Apsides(mu, end.RadiusM, end.UpMs, end.AlongMs);
            // At this rate it would take more passes than allowed.
            if ((state.Apo - exit.Apo) * MaxPasses < state.Apo - c.ParkM)
                break;
            double trim = Math.Abs(DragArc.SpeedAtApsis(mu, state.Apo, peri) - DragArc.SpeedAtApsis(mu, state.Apo, state.ExitPeri));
            hottest = Math.Max(hottest, pass.PeakFluxWm2);
            state = new FirstPass(peri, pass, exit.Apo, exit.Peri, state.DeltaVMs + trim, state.TimeS + DragArc.Period(mu, state.ExitPeri, state.Apo));
        }
        if (best == null)
            return No(strategy, "one pass is all it takes, or the passes shed too little");
        TryFirstPass(c, w.HeatShare, burn, out var first);
        return best with { PeriapsisM = first.Peri };
    }
}
