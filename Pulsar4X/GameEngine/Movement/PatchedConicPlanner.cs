using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement;

/// <summary>
/// Patched conic: escape the departure planet, cruise in the common ancestor's frame,
/// capture at the target. The porkchop picks the cheapest window. A few iterations move
/// that window from the planet's centre out to the real sphere exit.
/// Up to two spheres each side (<see cref="PatchedConic.TryGetChains"/>). From a moon
/// (Luna to Ellie) the one burn is at the moon: it leaves the moon's sphere on the
/// hyperbola round the planet whose excess is the window's, at the cheapest phase of the
/// moon's month. To a moon (Mars to Luna) the cruise aims at the point where the
/// hyperbola that reaches the moon enters the planet's sphere; inside it a second
/// correction (<see cref="TryCorrection"/> in the planet's frame) aims at the moon.
/// </summary>
internal static class PatchedConicPlanner
{
    /// <summary>
    /// Spare Δv held back for the one mid-course burn. Counted in the budget check,
    /// not in <see cref="Plan.TotalDeltaV"/>.
    /// </summary>
    internal const double CorrectionAllowance = TransferWindows.CorrectionAllowanceMps;

    const double ExitSettleMetres = 1000e3;
    const int Iterations = 5;
    /// <summary>Passes after <see cref="Iterations"/> that take half of each retarget's step.</summary>
    const int RelaxedIterations = 10;
    const double YearSeconds = 365.25 * 24 * 3600;

    internal struct Plan
    {
        public bool Feasible;
        public string Reason;
        public DateTime DepartAt;
        public DateTime ArriveAt;
        public DateTime ExitAt;
        public KeplerElements EscapeStart;
        public KeplerElements EscapeEnd;
        public Vector3 VInf;
        public Vector3 ExitPosition;
        public Vector3 ExitVelocity;
        public Vector3 LambertPosition;
        public Vector3 LambertVelocity;
        public double EscapeDeltaV;
        public double CaptureDeltaV;
        public double TotalDeltaV;
        public double PlaneChange;
        public Vector3 ApproachVInf;
        public bool HasFlownWindow;
        public TransferWindow Flown;
        public bool HasTiming;
        public bool CanPick;
        public DepartureTiming Timing;
        public string TimingNote;
        public WindowAnswer TimingAnswer;
        /// <summary>
        /// Two levels down (Mars to Luna): the planet whose sphere the ship enters first, when, and
        /// where relative to it. The mid-course burn aims there. Zero for one level down.
        /// </summary>
        public int EntryBodyId;
        public DateTime EntryAt;
        public Vector3 EntryOffset;
    }

    internal static Plan TryPlan(
        Entity ship, Entity target, DateTime now, double budget,
        double arrivalPeriapsis = 0, double arrivalApoapsis = 0,
        DepartureTiming timing = DepartureTiming.BestWindow,
        TransferWindow? picked = null)
    {
        try
        {
            return Solve(ship, target, now, budget, arrivalPeriapsis, arrivalApoapsis, picked, timing);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail("transfer did not converge");
        }
    }

    /// <summary>
    /// Same iteration as <see cref="TryPlan"/>, starting from a chosen porkchop cell
    /// instead of scanning for the cheapest window. The cell's dates and v-infinity
    /// are a hint; the exit state is solved again from the parking orbit.
    /// </summary>
    internal static Plan TryPlanFromWindow(
        Entity ship, Entity target, DateTime now, double budget, TransferWindow window,
        double arrivalPeriapsis = 0, double arrivalApoapsis = 0)
    {
        try
        {
            if (window.Arrive <= window.Depart || !(window.DepartDeltaV.Length() > 1))
                return Fail("transfer did not converge");
            return Solve(ship, target, now, budget, arrivalPeriapsis, arrivalApoapsis, window, priceAlternative: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail("transfer did not converge");
        }
    }

    static Plan Solve(
        Entity ship, Entity target, DateTime now, double budget,
        double arrivalPeriapsis, double arrivalApoapsis,
        TransferWindow? hint = null,
        DepartureTiming timing = DepartureTiming.BestWindow,
        bool priceAlternative = true)
    {
        if (ship == null || target == null)
            return Fail("transfer did not converge");
        if (!PatchedConic.TryGetChains(ship, target, out var ancestor, out var climb, out var descent))
            return Fail("target is under a different SOI parent; no interplanetary transfer maths yet");
        if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbit))
            return Fail("transfer did not converge");

        // One level each side (Earth to Mars) uses planet == home and arrival == target, and runs
        // the same calls as before chains: TryEscape, TryRetarget, TryAim.
        bool multiLevel = climb.Count + descent.Count > 2;
        var planet = climb[0];
        var home = climb[^1];
        var arrival = descent[0];
        if (!planet.TryGetDataBlob<OrbitDB>(out _) || !target.TryGetDataBlob<OrbitDB>(out var targetOrbit))
            return Fail("transfer did not converge");
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassDb))
            return Fail("transfer did not converge");
        if (!home.TryGetDataBlob<OrbitDB>(out var homeOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!arrival.TryGetDataBlob<OrbitDB>(out var arrivalOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (multiLevel && timing == DepartureTiming.PickOnPorkchop)
            timing = DepartureTiming.BestWindow;

        double shipMass = shipMassDb.MassTotal;
        double muPlanet = OrbitMath.SGP(planet, ship);
        double muTarget = OrbitMath.SGP(target, ship);
        double muStar = OrbitMath.SGP(ancestor, ship);
        double muHome = OrbitMath.SGP(home, ship);
        double muArrival = OrbitMath.SGP(arrival, ship);
        double rPark = shipOrbit.GetPosition(now).Length();
        double rp = arrivalPeriapsis > 0 ? arrivalPeriapsis : OrbitMath.LowOrbitRadius(target);
        if (!(muPlanet > 0) || !(muTarget > 0) || !(muStar > 0) || !(rPark > 1) || !(rp > 1))
            return Fail("transfer did not converge");

        var shipNow = PlanetState(shipOrbit, now);
        Vector3 parkingNormal = Vector3.Cross(shipNow.pos, shipNow.vel);
        if (parkingNormal.Length() < 1)
            parkingNormal = new Vector3(0, 0, 1);
        parkingNormal = Vector3.Normalise(parkingNormal);

        // A moon's states over one of its months: the porkchop prices the best phase of it.
        var climbPhases = climb.Count > 1 ? Phases(planet.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB)), now) : null;
        var descentPhases = descent.Count > 1 ? Phases(targetOrbit, now) : null;
        double homeLow = OrbitMath.LowOrbitRadius(home);
        double arrivalLow = OrbitMath.LowOrbitRadius(arrival);

        // Δv at the parking orbit for an excess of w leaving home's sphere.
        double ClimbCost(Vector3 w)
        {
            if (climbPhases == null)
                return OrbitalMath.EscapeBurn(muPlanet, rPark, w.Length());
            double best = double.NaN;
            foreach (var (pos, vel) in climbPhases)
            {
                var (shortWay, longWay) = OutboundVelocities(muHome, pos, w, homeLow);
                foreach (var v in new[] { shortWay, longWay })
                {
                    double cost = OrbitalMath.EscapeBurn(muPlanet, rPark, (v - vel).Length());
                    if (double.IsFinite(cost) && !(cost >= best))
                        best = cost;
                }
            }
            return best;
        }

        // Capture Δv at the target for an approach excess of wIn at arrival's sphere.
        double DescentCost(Vector3 wIn)
        {
            if (descentPhases == null)
                return CaptureCost(muTarget, wIn.Length(), rp, arrivalApoapsis);
            double best = double.NaN;
            foreach (var (pos, vel) in descentPhases)
            {
                var (shortWay, longWay) = InboundVelocities(muArrival, pos, wIn, arrivalLow);
                foreach (var v in new[] { shortWay, longWay })
                {
                    double cost = CaptureCost(muTarget, (v - vel).Length(), rp, arrivalApoapsis);
                    if (double.IsFinite(cost) && !(cost >= best))
                        best = cost;
                }
            }
            return best;
        }

        double synodic = TransferWindows.SynodicSeconds(
            homeOrbit.OrbitalPeriod.TotalSeconds,
            arrivalOrbit.OrbitalPeriod.TotalSeconds);
        if (!double.IsFinite(synodic) || synodic > 3.0 * YearSeconds)
            synodic = 3.0 * YearSeconds;
        DateTime departTo;
        try
        {
            departTo = now.AddSeconds(synodic);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Fail("transfer did not converge");
        }

        double r1 = homeOrbit.SemiMajorAxis;
        double r2 = arrivalOrbit.SemiMajorAxis;
        var band = TransferWindows.HohmannTofBand(muStar, r1, r2);

        bool haveHint = hint is TransferWindow hintedCheck
            && hintedCheck.Arrive > hintedCheck.Depart
            && hintedCheck.DepartDeltaV.Length() > 1
            && double.IsFinite(hintedCheck.DepartDeltaV.X + hintedCheck.DepartDeltaV.Y + hintedCheck.DepartDeltaV.Z);
        if (timing == DepartureTiming.PickOnPorkchop && !haveHint)
            return Fail("Pick a cell on the porkchop.", canPick: true);

        WindowAnswer timingAnswer = default;
        TransferWindow window;
        if (haveHint && !priceAlternative)
        {
            window = hint.GetValueOrDefault();
        }
        else
        {
        double DepartCost(Vector3 vInfVec, Vector3 pos)
        {
            double v = vInfVec.Length();
            if (!(v > 1) || !double.IsFinite(v))
                return double.NaN;
            return ClimbCost(vInfVec);
        }

        double ArriveCost(Vector3 vInfVec, Vector3 pos)
        {
            double v = vInfVec.Length();
            if (!(v > 1) || !double.IsFinite(v))
                return double.NaN;
            return DescentCost(vInfVec);
        }

        (Vector3 pos, Vector3 vel) Origin(DateTime t) => PatchedConic.StateRelativeToAncestor(home, ancestor, t);
        (Vector3 pos, Vector3 vel) Dest(DateTime t) => PatchedConic.StateRelativeToAncestor(arrival, ancestor, t);

        var coarse = TransferWindows.Scan(
            muStar, Origin, Dest, now, departTo, 31, band.tofMin, band.tofMax, 21,
            DepartCost, ArriveCost, prograde: true);
        if (!coarse.HasBest && !haveHint)
            return Fail("transfer did not converge", canPick: true);

        double span = (departTo - now).TotalSeconds;
        double cap = TransferPlanner.WaitCapSeconds(band.tofMin, band.tofMax, span);
        double affordable = budget - CorrectionAllowance;
        DepartureTiming seedTiming = haveHint ? DepartureTiming.BestWindow : timing;
        if (coarse.Departures.Length > 0)
            timingAnswer = TransferPlanner.Choose(coarse, affordable, cap, seedTiming, null);

        if (haveHint)
        {
            window = hint.GetValueOrDefault();
        }
        else
        {
            // Best window on this coarse grid is the earliest cell within 10% of the
            // floor. A step here is weeks, so that cell can leave the Hohmann basin
            // (212 days instead of ~259). Depart now is one column and keeps its own
            // seed. Same-sphere transfers still use the 10% rule in TransferPlanner.Choose.
            bool departNow = timing == DepartureTiming.DepartNow
                && timingAnswer.Feasible && timingAnswer.Window.IsFinite;
            TransferWindow seed = departNow ? timingAnswer.Window : coarse.Best;
            if (!seed.IsFinite)
                return Stamp(Fail("transfer did not converge", canPick: true), timing, timingAnswer);

            double departSpan = synodic / 30.0;
            double tofSpan = (band.tofMax - band.tofMin) / 20.0;
            double chosenTof = (seed.Arrive - seed.Depart).TotalSeconds;
            DateTime fineFrom = seed.Depart.AddSeconds(-departSpan);
            if (fineFrom < now)
                fineFrom = now;
            DateTime fineTo = seed.Depart.AddSeconds(departSpan);
            if (fineTo <= fineFrom)
                fineTo = fineFrom.AddDays(1);
            double fineTofMin = Math.Max(86400, chosenTof - tofSpan);
            double fineTofMax = Math.Max(fineTofMin + 86400, chosenTof + tofSpan);

            var fine = TransferWindows.Scan(
                muStar, Origin, Dest, fineFrom, fineTo, 15, fineTofMin, fineTofMax, 15,
                DepartCost, ArriveCost, prograde: true);
            window = fine.HasBest ? fine.Best : seed;
        }
        }

        Vector3 vInf = window.DepartDeltaV;
        if (!(vInf.Length() > 1) || !double.IsFinite(vInf.X + vInf.Y + vInf.Z))
            return Fail("transfer did not converge");

        DateTime arrive = window.Arrive;
        Vector3 approach = window.ArriveDeltaV;
        Vector3 exitPos = default;
        Vector3 exitVel = default;
        Vector3 prevExit = default;
        DateTime exitAt = default;
        DateTime burnAt = default;
        KeplerElements escapeStart = default;
        KeplerElements escapeEnd = default;
        double escapeDv = 0;
        double planeDv = 0;
        bool haveExit = false;
        bool settled = false;

        // Two levels up: the moment the ship should leave the moon's sphere, and which of the
        // two hyperbolas round home it rides (straight out, or falling past home first). Chosen
        // once, on the first pass, as the cheapest phase of the moon's month.
        DateTime moonExitAim = default;
        bool climbLongWay = false;
        // Two levels down: when the ship reaches the target moon, which hyperbola round arrival
        // brings it there, and where that hyperbola enters arrival's sphere.
        DateTime moonArrive = default;
        bool descentLongWay = false;
        DateTime entryAt = default;
        Vector3 entryOffset = default;
        Vector3 entryVel = default;
        if (descentPhases != null && !TryChooseDescent(approach, arrive, out moonArrive, out descentLongWay))
            return Fail("transfer did not converge");

        for (int iter = 0; iter < Iterations + RelaxedIterations; iter++)
        {
            bool escaped = climbPhases == null
                ? TryEscape(
                    vInf, shipOrbit, planet, shipMass, muPlanet, rPark, parkingNormal, now, window.Depart,
                    out burnAt, out escapeStart, out escapeEnd, out escapeDv, out planeDv,
                    out exitAt, out exitPos, out exitVel)
                : TryClimb(vInf, window.Depart);
            if (!escaped)
                return Fail("transfer did not converge");

            if (haveExit && (exitPos - prevExit).Length() < ExitSettleMetres)
            {
                settled = true;
                break;
            }

            prevExit = exitPos;
            haveExit = true;
            Vector3 next;
            if (descentPhases == null)
            {
                if (!TryRetarget(muStar, muTarget, ancestor, target, vInf, exitPos, exitVel, exitAt, arrive, rp, approach, out next, out approach))
                    return Fail("transfer did not converge");
            }
            else if (!TryRetargetEntry(vInf, out next, out approach))
            {
                return Fail("transfer did not converge");
            }
            // Near a 180° transfer the Lambert plane is poorly defined, and the excess's
            // out-of-plane part overshoots on each pass (Earth to Ellie in 2051: 4, 32, 1,
            // 35, -3 m/s). At the edge of Earth's sphere that moves the exit by more than
            // ExitSettleMetres, so the plain passes never settle. Later passes take half
            // the step, which damps the swing.
            vInf = iter < Iterations ? next : (vInf + next) * 0.5;
            if (!(vInf.Length() > 1) || vInf.Length() > 100_000)
                return Fail("transfer did not converge");
        }

        if (!settled)
            return Fail("transfer did not converge");

        double captureDv;
        Vector3 aimPos;
        Vector3 aimVel;
        if (descentPhases == null)
        {
            if (!TryAim(muStar, muTarget, ancestor, target, exitPos, exitAt, arrive, rp, approach,
                    out aimPos, out aimVel, out _, out captureDv))
                return Fail("transfer did not converge");
        }
        else
        {
            if (!TryEntry(approach) || !TryMoonExcess(approach, out Vector3 moonExcess))
                return Fail("transfer did not converge");
            captureDv = CaptureCost(muTarget, moonExcess.Length(), rp, arrivalApoapsis);
            var arrivalAtEntry = PatchedConic.StateRelativeToAncestor(arrival, ancestor, entryAt);
            aimPos = arrivalAtEntry.pos + entryOffset;
            aimVel = arrivalAtEntry.vel + entryVel;
            arrive = moonArrive;
            if (!double.IsFinite(captureDv))
                return Fail("transfer did not converge");
        }

        double trip = escapeDv + captureDv;
        double need = trip + CorrectionAllowance;
        if (!double.IsFinite(budget) || need > budget)
            return Stamp(Fail($"needs {need:N0} m/s Δv, have {budget:N0} m/s"), timing, timingAnswer, multiLevel);

        var notes = new System.Collections.Generic.List<string>(3);
        if (climb.Count > 1)
            notes.Add("out through " + home.GetName(ship.FactionOwnerID) + "'s sphere");
        if (descent.Count > 1)
            notes.Add("in through " + arrival.GetName(ship.FactionOwnerID) + "'s sphere");
        if (planeDv > 1)
            notes.Add($"plane change {planeDv:N0} m/s");
        string reason = string.Join(", ", notes);
        // Depart is the Lambert epoch TryEscape aims the sphere exit at. PlanFromWindow
        // replans from this cell. The parking-orbit burn is earlier by the escape coast;
        // storing that burn here shifts the exit and the capture misses low orbit.
        var flown = new TransferWindow(window.Depart, arrive, vInf, approach, trip, vInf.Length(), approach.Length());
        return Stamp(new Plan
        {
            Feasible = true,
            Reason = reason,
            DepartAt = burnAt,
            ArriveAt = arrive,
            ExitAt = exitAt,
            EscapeStart = escapeStart,
            EscapeEnd = escapeEnd,
            VInf = vInf,
            ExitPosition = exitPos,
            ExitVelocity = exitVel,
            LambertPosition = aimPos,
            LambertVelocity = aimVel,
            EscapeDeltaV = escapeDv,
            CaptureDeltaV = captureDv,
            TotalDeltaV = trip,
            PlaneChange = planeDv,
            ApproachVInf = approach,
            // A porkchop cell is replanned by PlanFromWindow, which flies one level only.
            HasFlownWindow = !multiLevel && arrive > burnAt && vInf.Length() > 1 && flown.IsFinite,
            Flown = flown,
            EntryBodyId = descentPhases != null ? arrival.Id : 0,
            EntryAt = entryAt,
            EntryOffset = entryOffset,
        }, timing, timingAnswer, multiLevel);

        // Burn at the moon so the ship leaves its sphere on the hyperbola round home whose
        // excess is w, then follow that hyperbola out of home's sphere.
        bool TryClimb(Vector3 w, DateTime leaveHomeAt)
        {
            if (moonExitAim == default && !TryChooseClimb(w, leaveHomeAt, out moonExitAim, out climbLongWay))
                return false;

            if (!planet.TryGetDataBlob<OrbitDB>(out var planetOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var moonState = PlanetState(planetOrbitDB, moonExitAim);
            var (shortWay, longWay) = OutboundVelocities(muHome, moonState.pos, w, homeLow);
            Vector3 wMoon = (climbLongWay ? longWay : shortWay) - moonState.vel;
            if (!Finite(wMoon))
                return false;

            DateTime moonExitAt = default;
            Vector3 moonExitPos = default;
            Vector3 moonExitVel = default;
            for (int k = 0; k < ClimbIterations; k++)
            {
                // The exit state is in home's frame: the moon's state plus the ship's.
                if (!TryEscape(
                        wMoon, shipOrbit, planet, shipMass, muPlanet, rPark, parkingNormal, now, moonExitAim,
                        out burnAt, out escapeStart, out escapeEnd, out escapeDv, out planeDv,
                        out moonExitAt, out moonExitPos, out moonExitVel))
                    return false;
                var (sw, lw) = OutboundVelocities(muHome, moonExitPos, w, homeLow);
                Vector3 wanted = climbLongWay ? lw : sw;
                if (!Finite(wanted))
                    return false;
                Vector3 miss = wanted - moonExitVel;
                if (miss.Length() < 0.5)
                    break;
                wMoon += miss;
            }

            if (!TrySphereCrossing(muHome, moonExitPos, moonExitVel, moonExitAt, home.GetSOI_m(), true,
                    out exitAt, out Vector3 crossPos, out Vector3 crossVel))
                return false;
            var homeState = PlanetState(homeOrbit, exitAt);
            exitPos = homeState.pos + crossPos;
            exitVel = homeState.vel + crossVel;
            return Finite(exitPos) && Finite(exitVel);
        }

        // The cheapest phase of the moon's month: when to leave its sphere so the ship is out of
        // home's sphere about when the window departs.
        bool TryChooseClimb(Vector3 w, DateTime leaveHomeAt, out DateTime aim, out bool longWay)
        {
            aim = default;
            longWay = false;
            if (!planet.TryGetDataBlob<OrbitDB>(out var moonOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            double month = moonOrbit.OrbitalPeriod.TotalSeconds;
            double travel = (home.GetSOI_m() - moonOrbit.SemiMajorAxis) / w.Length();
            double best = double.NaN;
            for (int j = 0; j < PhaseSamples; j++)
            {
                DateTime t = After(leaveHomeAt, -travel + month * ((j + 0.5) / PhaseSamples - 0.5));
                if (t <= now)
                    continue;
                var moonState = PlanetState(moonOrbit, t);
                var (shortWay, longWayV) = OutboundVelocities(muHome, moonState.pos, w, homeLow);
                for (int way = 0; way < 2; way++)
                {
                    Vector3 v = way == 0 ? shortWay : longWayV;
                    double cost = OrbitalMath.EscapeBurn(muPlanet, rPark, (v - moonState.vel).Length());
                    if (double.IsFinite(cost) && !(cost >= best))
                    {
                        best = cost;
                        aim = t;
                        longWay = way == 1;
                    }
                }
            }
            return aim != default;
        }

        // The cheapest phase of the target moon's month near the window's arrival.
        bool TryChooseDescent(Vector3 wIn, DateTime near, out DateTime at, out bool longWay)
        {
            at = default;
            longWay = false;
            double month = targetOrbit.OrbitalPeriod.TotalSeconds;
            double best = double.NaN;
            for (int j = 0; j < PhaseSamples; j++)
            {
                DateTime t = After(near, month * ((j + 0.5) / PhaseSamples - 0.5));
                var moonState = PlanetState(targetOrbit, t);
                var (shortWay, longWayV) = InboundVelocities(muArrival, moonState.pos, wIn, arrivalLow);
                for (int way = 0; way < 2; way++)
                {
                    Vector3 v = way == 0 ? shortWay : longWayV;
                    double cost = CaptureCost(muTarget, (v - moonState.vel).Length(), rp, arrivalApoapsis);
                    if (double.IsFinite(cost) && !(cost >= best))
                    {
                        best = cost;
                        at = t;
                        longWay = way == 1;
                    }
                }
            }
            return at != default;
        }

        // Velocity round arrival as the ship reaches the moon, on the hyperbola whose approach excess is wIn.
        Vector3 AtMoon(Vector3 wIn)
        {
            var moonState = PlanetState(targetOrbit, moonArrive);
            var (shortWay, longWay) = InboundVelocities(muArrival, moonState.pos, wIn, arrivalLow);
            return descentLongWay ? longWay : shortWay;
        }

        bool TryMoonExcess(Vector3 wIn, out Vector3 excess)
        {
            excess = AtMoon(wIn) - PlanetState(targetOrbit, moonArrive).vel;
            return Finite(excess);
        }

        // Where and when that hyperbola crosses into arrival's sphere.
        bool TryEntry(Vector3 wIn)
        {
            Vector3 v = AtMoon(wIn);
            if (!Finite(v))
                return false;
            var moonPos = PlanetState(targetOrbit, moonArrive).pos;
            return TrySphereCrossing(muArrival, moonPos, v, moonArrive, arrival.GetSOI_m(), false,
                out entryAt, out entryOffset, out entryVel);
        }

        // Lambert from home's sphere exit to the entry point. The departure excess takes the
        // velocity Lambert wants at the exit, as TryRetarget does; the approach excess takes the
        // difference between Lambert's arrival and the planned entry velocity.
        bool TryRetargetEntry(Vector3 vInfIn, out Vector3 nextVInf, out Vector3 nextApproach)
        {
            nextVInf = default;
            nextApproach = approach;
            if (!TryEntry(approach))
                return false;
            double tof = (entryAt - exitAt).TotalSeconds;
            if (!(tof > 3600) || !double.IsFinite(tof))
                return false;
            var arrivalAtEntry = PatchedConic.StateRelativeToAncestor(arrival, ancestor, entryAt);
            Vector3 aim = arrivalAtEntry.pos + entryOffset;
            if (!LambertSolver.TrySolve(muStar, exitPos, aim, tof, true, out Vector3 v1, out Vector3 v2))
                return false;
            nextVInf = vInfIn + (v1 - exitVel);
            nextApproach = approach + ((v2 - arrivalAtEntry.vel) - entryVel);
            return Finite(nextVInf) && Finite(nextApproach);
        }
    }

    /// <summary>Phases of a moon's month sampled for pricing: its states relative to its parent.</summary>
    const int PhaseSamples = 48;
    /// <summary>Passes that refit the moon's escape so its exit matches the hyperbola round home.</summary>
    const int ClimbIterations = 8;

    static (Vector3 pos, Vector3 vel)[] Phases(OrbitDB moonOrbit, DateTime from)
    {
        double month = moonOrbit.OrbitalPeriod.TotalSeconds;
        var states = new (Vector3 pos, Vector3 vel)[PhaseSamples];
        for (int j = 0; j < PhaseSamples; j++)
            states[j] = PlanetState(moonOrbit, After(from, month * j / PhaseSamples));
        return states;
    }

    /// <summary>
    /// Velocities at <paramref name="r"/> on the two hyperbolas round a body of <paramref name="mu"/>
    /// whose outgoing excess is <paramref name="w"/> (both in the body's frame). With θ the angle from r
    /// to w and D = √(w² + 4μ / (r(1 + cos θ))), the short way, straight out with periapsis behind it, is
    /// ((D − w)/2) r̂ + ((D + w)/2) ŵ; the long way, falling past periapsis first, is
    /// −((D + w)/2) r̂ − ((D − w)/2) ŵ, and is NaN when that periapsis is under
    /// <paramref name="minPeriapsis"/>. Both come from the conserved eccentricity vector and energy.
    /// Both are NaN when w points straight back through the body.
    /// </summary>
    internal static (Vector3 shortWay, Vector3 longWay) OutboundVelocities(double mu, Vector3 r, Vector3 w, double minPeriapsis)
    {
        var nan = new Vector3(double.NaN, double.NaN, double.NaN);
        double rLen = r.Length();
        double wLen = w.Length();
        if (!(rLen > 0) || !(wLen > 0) || !(mu > 0) || !double.IsFinite(rLen + wLen))
            return (nan, nan);
        Vector3 rHat = r / rLen;
        Vector3 wHat = w / wLen;
        double onePlusCos = 1 + Math.Clamp(Vector3.Dot(rHat, wHat), -1, 1);
        if (!(onePlusCos > 1e-9))
            return (nan, nan);
        double d = Math.Sqrt(wLen * wLen + 4 * mu / (rLen * onePlusCos));
        Vector3 shortWay = rHat * ((d - wLen) / 2) + wHat * ((d + wLen) / 2);
        Vector3 longWay = rHat * (-(d + wLen) / 2) + wHat * ((wLen - d) / 2);
        double h = Vector3.Cross(r, longWay).Length();
        double p = h * h / mu;
        double e = Math.Sqrt(1 + p * wLen * wLen / mu);
        if (!(p / (1 + e) > minPeriapsis))
            longWay = nan;
        return (shortWay, longWay);
    }

    /// <summary>
    /// The arriving form of <see cref="OutboundVelocities"/>: velocities at <paramref name="r"/> on the
    /// hyperbolas whose approach excess (velocity far out, coming in) is <paramref name="wIn"/>.
    /// The time reverse of leaving with −wIn.
    /// </summary>
    internal static (Vector3 shortWay, Vector3 longWay) InboundVelocities(double mu, Vector3 r, Vector3 wIn, double minPeriapsis)
    {
        var (shortWay, longWay) = OutboundVelocities(mu, r, -wIn, minPeriapsis);
        return (-shortWay, -longWay);
    }

    /// <summary>
    /// The next crossing of <paramref name="radius"/> outbound, or the last one inbound
    /// (<paramref name="outbound"/> false), on the hyperbola through <paramref name="pos"/>,
    /// <paramref name="vel"/> round a body of <paramref name="mu"/>. All in that body's frame.
    /// </summary>
    internal static bool TrySphereCrossing(
        double mu, Vector3 pos, Vector3 vel, DateTime at, double radius, bool outbound,
        out DateTime when, out Vector3 crossPos, out Vector3 crossVel)
    {
        when = default;
        crossPos = default;
        crossVel = default;
        if (!(radius > 0) || !Finite(pos) || !Finite(vel))
            return false;
        var ke = OrbitalMath.KeplerFromPositionAndVelocity(mu, pos, vel, at);
        double e = ke.Eccentricity;
        double a = ke.SemiMajorAxis;
        if (!(e > 1) || !(a < 0) || !(ke.MeanMotion > 0))
            return false;
        double p = a * (1 - e * e);
        double cosNu = (p / radius - 1) / e;
        if (!(cosNu >= -1 && cosNu <= 1))
            return false;
        double nu = Math.Acos(cosNu);
        if (!outbound)
            nu = -nu;
        // Signed seconds from periapsis: Mh / n, at the crossing and now.
        double seconds = OrbitalMath.TimeFromTrueAnomalyHyperbolic(mu, a, e, nu) - ke.MeanAnomalyAtEpoch / ke.MeanMotion;
        if (outbound ? !(seconds > 0) : !(seconds < 0))
            return false;
        when = After(at, seconds);
        var state = OrbitalMath.GetStateVectors3D(ke, when);
        crossPos = state.position;
        crossVel = state.velocity;
        return Finite(crossPos) && Finite(crossVel);
    }

    static bool Finite(Vector3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    static DateTime After(DateTime from, double seconds)
    {
        try
        {
            return from.AddSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return seconds < 0 ? DateTime.MinValue : DateTime.MaxValue;
        }
    }

    /// <summary>
    /// Hyperbola whose outgoing asymptote is <paramref name="vInf"/>, burned at periapsis
    /// on the parking orbit. The epoch is periapsis, which is what
    /// <see cref="OrbitMath.TimeToRadius"/> assumes for a hyperbola.
    /// </summary>
    static bool TryEscape(
        Vector3 vInf, OrbitDB shipOrbit, Entity planet, double shipMass, double mu, double rPark,
        Vector3 parkingNormal, DateTime now, DateTime windowDepart,
        out DateTime burnAt, out KeplerElements startKe, out KeplerElements endKe,
        out double escapeDv, out double planeDv,
        out DateTime exitAt, out Vector3 exitPos, out Vector3 exitVel)
    {
        burnAt = default;
        startKe = default;
        endKe = default;
        escapeDv = 0;
        planeDv = 0;
        exitAt = default;
        exitPos = default;
        exitVel = default;

        double vInfMag = vInf.Length();
        if (!(vInfMag > 1) || !(mu > 0) || !(rPark > 1))
            return false;

        var shape = OrbitalMath.HyperbolaForPeriapsis(mu, vInfMag, rPark);
        double e = shape.e;
        double a = shape.a;
        if (!(e > 1) || !double.IsFinite(a))
            return false;

        double thetaInf = Math.Acos(Math.Clamp(-1.0 / e, -1, 1));
        Vector3 pHat = PeriapsisDirection(vInf, parkingNormal, thetaInf);
        Vector3 periPos = pHat * rPark;
        double vPeri = Math.Sqrt(vInfMag * vInfMag + 2.0 * mu / rPark);
        Vector3 nHyp = Vector3.Cross(pHat, vInf);
        if (nHyp.Length() < 1e-6)
            nHyp = parkingNormal;
        nHyp = Vector3.Normalise(nHyp);
        Vector3 vDir = Vector3.Cross(nHyp, pHat);
        if (Vector3.Dot(vDir, vInf) < 0)
            vDir = -vDir;
        vDir = Vector3.Normalise(vDir);
        Vector3 periVel = vDir * vPeri;

        Vector3 circDir = Vector3.Cross(parkingNormal, pHat);
        if (circDir.Length() < 1e-8)
            return false;
        circDir = Vector3.Normalise(circDir);
        Vector3 circVel = circDir * Math.Sqrt(mu / rPark);
        Vector3 burn = periVel - circVel;
        escapeDv = burn.Length();
        planeDv = Math.Abs(Vector3.Dot(burn, parkingNormal));
        if (!double.IsFinite(escapeDv))
            return false;

        var probe = Hyperbola(a, e, periPos, periVel, mu, now);
        if (!PatchedConic.ExitStateAtSphere(probe, planet, shipMass, out DateTime probeExit, out _, out _))
            return false;
        double tEscape = (probeExit - now).TotalSeconds;
        if (!(tEscape > 0) || !double.IsFinite(tEscape))
            return false;

        double nShip = shipOrbit.MeanMotion;
        if (!(nShip > 0) || !double.IsFinite(nShip))
            nShip = Math.Sqrt(mu / (rPark * rPark * rPark));
        double want = Lon(periPos, parkingNormal);
        double have = Lon(shipOrbit.GetPosition(now), parkingNormal);
        double wait = WrapPositive(want - have) / nShip;
        DateTime first;
        try
        {
            first = now.AddSeconds(wait);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        double period = 2.0 * Math.PI / nShip;
        double target = (windowDepart - first).TotalSeconds - tEscape;
        int laps = (int)Math.Round(target / period);
        if (laps < 0)
            laps = 0;
        if (laps > 100000)
            laps = 100000;
        try
        {
            burnAt = first.AddSeconds(laps * period);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        startKe = OrbitMath.KeplerFromPositionAndVelocity(mu, periPos, circVel, burnAt);
        endKe = OrbitMath.KeplerFromPositionAndVelocity(mu, periPos, periVel, burnAt);
        var escape = Hyperbola(endKe.SemiMajorAxis, endKe.Eccentricity, periPos, periVel, mu, burnAt);
        // Angles from the state, epoch pinned to periapsis, mean anomaly left at 0
        // so TimeToRadius and the processor agree.
        escape.Inclination = endKe.Inclination;
        escape.LoAN = endKe.LoAN;
        escape.AoP = endKe.AoP;
        escape.MeanAnomalyAtEpoch = 0;
        escape.TrueAnomalyAtEpoch = 0;
        escape.Epoch = burnAt;
        endKe = escape;

        return PatchedConic.ExitStateAtSphere(escape, planet, shipMass, out exitAt, out exitPos, out exitVel);
    }

    static KeplerElements Hyperbola(double a, double e, Vector3 periPos, Vector3 periVel, double mu, DateTime epoch)
    {
        var ke = OrbitMath.KeplerFromPositionAndVelocity(mu, periPos, periVel, epoch);
        ke.SemiMajorAxis = a;
        ke.Eccentricity = e;
        ke.Epoch = epoch;
        ke.MeanAnomalyAtEpoch = 0;
        ke.TrueAnomalyAtEpoch = 0;
        ke.StandardGravParameter = mu;
        return ke;
    }

    static bool TryRetarget(
        double muStar, double muTarget, Entity ancestor, Entity target,
        Vector3 vInfIn,
        Vector3 exitPos, Vector3 exitVel, DateTime exitAt, DateTime arrive, double rp,
        Vector3 approach, out Vector3 vInf, out Vector3 nextApproach)
    {
        vInf = default;
        nextApproach = approach;
        if (!TryAim(muStar, muTarget, ancestor, target, exitPos, exitAt, arrive, rp, approach,
                out _, out Vector3 arriveVel, out Vector3 departVel, out _))
            return false;

        // departVel is the sun-frame velocity Lambert wants at the sphere exit.
        // The frames are parallel, so the same vector is the correction to the excess.
        Vector3 corrected = vInfIn + (departVel - exitVel);
        if (!double.IsFinite(corrected.X + corrected.Y + corrected.Z))
            return false;

        var tgt = PatchedConic.StateRelativeToAncestor(target, ancestor, arrive);
        Vector3 excess = arriveVel - tgt.vel;
        if (!double.IsFinite(excess.X + excess.Y + excess.Z))
            return false;

        vInf = corrected;
        nextApproach = excess;
        return true;
    }

    static bool TryAim(
        double muStar, double muTarget, Entity ancestor, Entity target,
        Vector3 exitPos, DateTime exitAt, DateTime arrive, double rp, Vector3 approach,
        out Vector3 aimPos, out Vector3 aimVel, out Vector3 departVel, out double captureDv)
    {
        aimPos = default;
        aimVel = default;
        departVel = default;
        captureDv = 0;
        double tof = (arrive - exitAt).TotalSeconds;
        if (!(tof > 3600) || !double.IsFinite(tof))
            return false;

        var tgt = PatchedConic.StateRelativeToAncestor(target, ancestor, arrive);
        double b = 0;
        double vApp = approach.Length();
        if (vApp > 1)
        {
            try
            {
                b = OrbitalMath.HyperbolaForPeriapsis(muTarget, vApp, rp).b;
            }
            catch (ArgumentOutOfRangeException)
            {
                b = 0;
            }
        }

        Vector3 aim = tgt.pos;
        if (b > 1 && vApp > 1)
        {
            Vector3 n = Vector3.Cross(tgt.pos, tgt.vel);
            if (n.Length() < 1)
                n = new Vector3(0, 0, 1);
            Vector3 bHat = Vector3.Cross(approach, n);
            if (bHat.Length() < 1e-3)
                bHat = Vector3.Cross(approach, new Vector3(0, 0, 1));
            if (bHat.Length() > 1e-8)
                aim += Vector3.Normalise(bHat) * b;
        }

        if (!LambertSolver.TrySolve(muStar, exitPos, aim, tof, true, out Vector3 v1, out Vector3 v2))
            return false;

        Vector3 vInfArrive = v2 - tgt.vel;
        double mag = vInfArrive.Length();
        if (!(mag > 0) || !double.IsFinite(mag))
            return false;
        captureDv = CaptureCost(muTarget, mag, rp, 0);
        if (!double.IsFinite(captureDv))
            return false;
        aimPos = aim;
        aimVel = v2;
        departVel = v1;
        return true;
    }

    static Vector3 PeriapsisDirection(Vector3 vInf, Vector3 n, double thetaInf)
    {
        Vector3 u = Vector3.Normalise(vInf);
        double cosInf = Math.Cos(thetaInf);
        Vector3 uIn = u - n * Vector3.Dot(u, n);
        double uLen = uIn.Length();
        if (uLen < 1e-8)
        {
            Vector3 fallback = Vector3.Cross(n, new Vector3(1, 0, 0));
            if (fallback.Length() < 1e-6)
                fallback = Vector3.Cross(n, new Vector3(0, 1, 0));
            return Vector3.Normalise(fallback);
        }

        Vector3 uHat = uIn / uLen;
        Vector3 side = Vector3.Cross(n, uHat);
        double cosA = Math.Clamp(cosInf / uLen, -1, 1);
        double sinA = Math.Sqrt(Math.Max(0, 1 - cosA * cosA));
        Vector3 back = uHat * cosA - side * sinA;
        Vector3 forward = uHat * cosA + side * sinA;
        double backScore = Vector3.Dot(Vector3.Cross(n, back), u);
        double forwardScore = Vector3.Dot(Vector3.Cross(n, forward), u);
        Vector3 p = backScore >= forwardScore ? back : forward;
        if (p.Length() < 1e-8)
            return uHat;
        return Vector3.Normalise(p);
    }

    static (Vector3 pos, Vector3 vel) PlanetState(OrbitDB orbit, DateTime at) =>
        (orbit.GetPosition(at), OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, at));

    static double CaptureCost(double mu, double vInf, double rp, double ra)
    {
        if (!(vInf > 0) || !(rp > 0))
            return double.NaN;
        if (ra > rp)
        {
            double vHyp = Math.Sqrt(vInf * vInf + 2.0 * mu / rp);
            double a = (rp + ra) / 2.0;
            double vEll = Math.Sqrt(mu * (2.0 / rp - 1.0 / a));
            return Math.Abs(vHyp - vEll);
        }
        return OrbitalMath.CaptureBurn(mu, vInf, rp);
    }

    static double Lon(Vector3 pos, Vector3 normal)
    {
        Vector3 n = Vector3.Normalise(normal);
        Vector3 axis = Math.Abs(Vector3.Dot(n, new Vector3(1, 0, 0))) > 0.9
            ? new Vector3(0, 1, 0)
            : new Vector3(1, 0, 0);
        Vector3 x = axis - n * Vector3.Dot(axis, n);
        x = Vector3.Normalise(x);
        Vector3 y = Vector3.Cross(n, x);
        Vector3 p = pos - n * Vector3.Dot(pos, n);
        return Math.Atan2(Vector3.Dot(p, y), Vector3.Dot(p, x));
    }

    static double WrapPositive(double a)
    {
        a %= 2.0 * Math.PI;
        if (a < 0)
            a += 2.0 * Math.PI;
        return a;
    }

    /// <summary>
    /// Lambert from the ship's real state to the aim point. The burn is the difference
    /// between the ship's velocity and the velocity that hits that point at <paramref name="arrive"/>.
    /// </summary>
    internal static bool TryCorrection(
        Entity ship, Entity target, Entity ancestor, DateTime now, DateTime arrive, double rp,
        out double deltaV, out KeplerElements start, out KeplerElements end)
    {
        deltaV = 0;
        start = default;
        end = default;
        if (ship == null || target == null || ancestor == null)
            return false;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit))
            return false;
        double muStar = OrbitMath.SGP(ancestor, ship);
        double muTarget = OrbitMath.SGP(target, ship);
        if (!(muStar > 0) || !(muTarget > 0) || !(rp > 1))
            return false;

        var state = PlanetState(orbit, now);
        if (!(state.pos.Length() > 1) || !double.IsFinite(state.vel.X + state.vel.Y + state.vel.Z))
            return false;

        var tgt = PatchedConic.StateRelativeToAncestor(target, ancestor, arrive);
        double tof = (arrive - now).TotalSeconds;
        if (!(tof > 3600))
            return false;
        if (!LambertSolver.TrySolve(muStar, state.pos, tgt.pos, tof, true, out Vector3 v1, out Vector3 v2))
            return false;

        Vector3 depart = v1;
        Vector3 approach = v2 - tgt.vel;
        if (TryAim(muStar, muTarget, ancestor, target, state.pos, now, arrive, rp, approach,
                out _, out _, out Vector3 aimed, out _))
            depart = aimed;

        Vector3 burn = depart - state.vel;
        deltaV = burn.Length();
        if (!double.IsFinite(deltaV))
            return false;
        start = OrbitMath.KeplerFromPositionAndVelocity(muStar, state.pos, state.vel, now);
        end = OrbitMath.KeplerFromPositionAndVelocity(muStar, state.pos, depart, now);
        return double.IsFinite(start.SemiMajorAxis) && double.IsFinite(end.SemiMajorAxis);
    }

    /// <summary>
    /// Lambert from the ship's real state to a point fixed to <paramref name="body"/>:
    /// <paramref name="offset"/> from it at <paramref name="arrive"/>, in <paramref name="ancestor"/>'s
    /// frame. Two levels down, the cruise aims at the entry into the planet's sphere this way.
    /// </summary>
    internal static bool TryCorrectionToPoint(
        Entity ship, Entity body, Entity ancestor, DateTime now, DateTime arrive, Vector3 offset,
        out double deltaV, out KeplerElements start, out KeplerElements end)
    {
        deltaV = 0;
        start = default;
        end = default;
        if (ship == null || body == null || ancestor == null || !Finite(offset))
            return false;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit))
            return false;
        double muStar = OrbitMath.SGP(ancestor, ship);
        if (!(muStar > 0))
            return false;

        var state = PlanetState(orbit, now);
        if (!(state.pos.Length() > 1) || !Finite(state.vel))
            return false;
        double tof = (arrive - now).TotalSeconds;
        if (!(tof > 3600))
            return false;
        Vector3 aim = PatchedConic.StateRelativeToAncestor(body, ancestor, arrive).pos + offset;
        if (!LambertSolver.TrySolve(muStar, state.pos, aim, tof, true, out Vector3 v1, out _))
            return false;

        deltaV = (v1 - state.vel).Length();
        if (!double.IsFinite(deltaV))
            return false;
        start = OrbitMath.KeplerFromPositionAndVelocity(muStar, state.pos, state.vel, now);
        end = OrbitMath.KeplerFromPositionAndVelocity(muStar, state.pos, v1, now);
        return double.IsFinite(start.SemiMajorAxis) && double.IsFinite(end.SemiMajorAxis);
    }

    static Plan Fail(string reason, bool canPick = false)
        => new Plan { Feasible = false, Reason = reason, CanPick = canPick };

    static Plan Stamp(Plan plan, DepartureTiming timing, WindowAnswer answer, bool multiLevel = false)
    {
        plan.HasTiming = answer.Scanned;
        // A transfer through more than one sphere is not flown from a picked cell.
        plan.CanPick = !multiLevel;
        plan.Timing = timing;
        plan.TimingNote = answer.Note ?? "";
        plan.TimingAnswer = answer;
        return plan;
    }
}
