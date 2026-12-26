using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Where a Spaceport ferry is in its round trip (<see cref="SpaceportFerryFlight"/>).</summary>
    public enum FerryStage
    {
        /// <summary>Standing on the colony's pad, nose up, its engines lighting.</summary>
        OnPad,
        /// <summary>Climbing from the pad to the gate below the ship: straight up, then a gravity turn over toward the ship.</summary>
        Ascent,
        /// <summary>From the gate in to the ship's docking point (over the hull when it is in the way).</summary>
        Approach,
        /// <summary>Held at the docking point: unloading, or refuelling through its hose.</summary>
        Docked,
        /// <summary>From the docking point out to the gate (under the hull when it is in the way).</summary>
        Departure,
        /// <summary>Coming down from the gate to the pad: flipped tail first half way down, its landing burn to touchdown.</summary>
        Descent,
        /// <summary>Down on the pad, engines off, before it is rolled into the Spaceport's hangar.</summary>
        Landed,
    }

    /// <summary>
    /// One Spaceport ferry at one moment of <see cref="SpaceportFerryFlight.Pose"/>, in the frame its route was given in (the ship's):
    /// where it is (metres), its nose (<see cref="Heading"/>, unit) and its top (<see cref="Up"/>, unit, square to the nose), the
    /// <see cref="Stage"/>, its main engines' <see cref="Thrust"/> (0..1), how solidly it is drawn (<see cref="Alpha"/>: fading in on
    /// the pad and out after landing), <see cref="ShipWeight"/> (0 at the pad end, 1 at the ship end: which end's drawing it is
    /// placed against on a perspective screen) and its height above the ground (<see cref="AltitudeM"/>).
    /// </summary>
    public readonly record struct FerryPose((double X, double Y, double Z) At, (double X, double Y, double Z) Heading,
        (double X, double Y, double Z) Up, FerryStage Stage, double Thrust, double Alpha, double ShipWeight, double AltitudeM)
    {
        /// <summary>The first stage under the ferry, or falling away from it; null with none (a single stage, or burnt up).</summary>
        public FerryBooster? Booster { get; init; }

        /// <summary>How hot its reentry plasma burns (<see cref="SpaceportFerryFlight.ReentryHeat"/>), 0..1: 0 except on the way down
        /// through air.</summary>
        public double Heat { get; init; }
    }

    /// <summary>
    /// A ferry's first-stage booster (<see cref="SpaceportFerryFlight.HasBooster"/>), in its route's frame: its middle, its nose and
    /// its top (unit), its engines' <paramref name="Thrust"/> (0..1; while <paramref name="Attached"/> they are the stack's) and how
    /// solidly it is drawn.
    /// </summary>
    public readonly record struct FerryBooster((double X, double Y, double Z) At, (double X, double Y, double Z) Heading,
        (double X, double Y, double Z) Up, bool Attached, double Thrust, double Alpha);

    /// <summary>
    /// The two ends of one Spaceport ferry's flight, all in one frame (the ship's: metres from its middle, +X its nose, +Y port, +Z out
    /// of the map; the world turned by the ship's heading): the planet's centre (<paramref name="Centre"/>) and radius, the colony's
    /// pad (<paramref name="Pad"/>, on the ground) with its normal (<paramref name="PadUp"/>) and north (<paramref name="PadNorth"/>),
    /// the ship's docking point (<paramref name="Dock"/>), the lane height (<paramref name="LaneM"/>: in above the dock, out below
    /// it), the ship's hull (<paramref name="Hull"/>, null: none to fly round) and the ferry's length.
    /// </summary>
    public readonly record struct FerryRoute((double X, double Y, double Z) Centre, double RadiusM, (double X, double Y, double Z) Pad,
        (double X, double Y, double Z) PadUp, (double X, double Y, double Z) PadNorth, (double X, double Y, double Z) Dock, double LaneM,
        HullEnvelope? Hull, double LengthM)
    {
        /// <summary>The planet's surface gravity, m/s^2: how the climb turns over and whether it takes a booster
        /// (<see cref="SpaceportFerryFlight.HasBooster"/>).</summary>
        public double GravityMps2 { get; init; }

        /// <summary>The ship's velocity over the turning ground, m/s (<see cref="FerryGround.ShipVelocityMps"/>), in this frame's axes: the
        /// climb is flown to where the ship will be when the ferry gets there.</summary>
        public (double X, double Y, double Z) ShipVelocityMps { get; init; }

        /// <summary>How the Spaceport looks, and so how its ferries come home.</summary>
        public SpaceportStyle Style { get; init; }

        /// <summary>The middle of the colony's runway, on the ground, and the way it runs (unit; zero when there is none: a winged ferry
        /// then lands upright on the pad).</summary>
        public (double X, double Y, double Z) Strip { get; init; }

        /// <inheritdoc cref="Strip"/>
        public (double X, double Y, double Z) StripAlong { get; init; }

        /// <summary>Whether the planet has air (<see cref="FerryGround.Atmosphere"/>): with it the ferry comes home on a shallow reentry
        /// arc, belly first, glowing; without it, on the ballistic retro-burn descent.</summary>
        public bool Atmosphere { get; init; }
    }

    /// <summary>
    /// One Spaceport ferry a ship flies this frame (<see cref="ShipIcon.Ferries"/>): its number (the same from pad to ship and back:
    /// the camera follows it by this), the round trip's share flown, its <see cref="Pose"/> and <see cref="Route"/> in the ship's
    /// frame (the pose already turned belly to the hull at a refuelling <see cref="Hold"/>), and the pose in the world: where it is
    /// (<see cref="AtM"/>, metres, on the map's plane as the ship and the planet are drawn), its nose and its top.
    /// </summary>
    public readonly record struct SpaceportFerry(int Index, double Phase, FerryPose Pose, FerryRoute Route, RefuelHose.Hold? Hold,
        Vector3 AtM, Vector3 Heading, Vector3 Up);

    /// <summary>
    /// A colony's pad as the map draws it now, world metres (<see cref="SpaceportFerryFlight"/>): the planet's centre on the map plane
    /// (<paramref name="CentreM"/>, its Z dropped as every map icon's is), its radius, the pad (<paramref name="PadM"/>: that centre
    /// plus <see cref="ColonySurfaceFrame.OffsetM(ColonyPadAnchor)"/>) and the pad's normal and north, turned with the body at the map's
    /// drawn time (<see cref="SysBodyIcon.SurfaceInWorld"/>).
    /// </summary>
    public readonly record struct FerryGround(Vector3 CentreM, double RadiusM, Vector3 PadM, Vector3 Up, Vector3 North)
    {
        /// <summary>The body's surface gravity, m/s^2 (<see cref="SysBodyIcon.GravityMps2"/>).</summary>
        public double GravityMps2 { get; init; }

        /// <summary>The ship's velocity now over the body's turning ground, m/s, world axes; zero when it is not in orbit of it.</summary>
        public Vector3 ShipVelocityMps { get; init; }

        /// <summary>How the colony's Spaceport looks.</summary>
        public SpaceportStyle Style { get; init; }

        /// <summary>The middle of the colony's runway (world metres) and the way it runs (unit); zero with no runway.</summary>
        public Vector3 StripM { get; init; }

        /// <inheritdoc cref="StripM"/>
        public Vector3 StripAlong { get; init; }

        /// <summary>Whether the body has air: its ferries then reenter on a shallow arc with a plasma sheath.</summary>
        public bool Atmosphere { get; init; }

        /// <summary>The pad <paramref name="pad"/> of a site whose world ground frame is <paramref name="frame"/> on a body centred at
        /// <paramref name="bodyCentreM"/>.</summary>
        public static FerryGround Of(Vector3 bodyCentreM, in ColonySurfaceFrame frame, ColonyPadAnchor pad)
        {
            var centre = new Vector3(bodyCentreM.X, bodyCentreM.Y, 0);
            return new FerryGround(centre, frame.RadiusM, centre + frame.OffsetM(pad), frame.Up, frame.North);
        }
    }

    /// <summary>
    /// Stitched shuttle flight 1223: a colony Spaceport's ferry flown as one continuous trip from the colony's pad
    /// (<see cref="ColonyGroundPatchCache.PadOf"/>) up to a ship's docking point and back down to the pad, the same at every zoom: the
    /// pad's ground patch (building scale), the planet (<see cref="PlanetaryTrafficLayer"/>) and the ship
    /// (<see cref="CargoShuttle.AddVisitors"/>'s docking and over and under routing) all draw it from this one pose. Visual only.
    /// <para>
    /// Timed by the round trip's share flown (<see cref="CargoShuttle.Phase"/>, <see cref="CargoShuttle.VisitorRoundTripS"/>): in to
    /// the ship up to <see cref="CargoShuttle.VisitorArriveShare"/>, held there to <see cref="CargoShuttle.VisitorLeaveShare"/>, back
    /// to the pad by the end. Going in: on the pad (<see cref="PadShare"/>, fading in, its engines lighting), the climb to the gate
    /// (<see cref="Gate"/>, <see cref="GateLengths"/> ferry lengths short of the dock on the planet's side) and the approach from the
    /// gate to the dock (<see cref="ApproachShare"/>). Coming back the same the other way: the departure to the gate, the descent and
    /// the last <see cref="PadShare"/> landed on the pad, fading out.
    /// </para>
    /// <para>
    /// The climb is one curve (<see cref="Track"/>) that stays put over the ground while the ship goes round: straight up off the pad
    /// along its normal (<see cref="VerticalShare"/>), a smooth kick over, then mostly along the ground, gathering speed, in the one
    /// plane through the pad and the place the ship will be at when the ferry gets there. The nose is along the curve until the engines
    /// cut (<see cref="CutoffShare"/>), then turns out to the ship while the ferry falls in with it; the last of it is straight out
    /// from the planet into the gate, at the speed the approach starts with. The way down is such a curve from where the ship was.
    /// </para>
    /// <para>
    /// How it ends is the Spaceport's look (<see cref="SpaceportStyle"/>). A winged ferry comes in belly first, flies a final approach
    /// in line with the runway, flares, touches down and rolls out. A tower's ferry flips tail first between
    /// <see cref="FlipStartShare"/> and <see cref="FlipEndShare"/> of the way down and comes down on its landing burn to be held by the
    /// tower's arms, <see cref="CatchLengths"/> up. A winged ferry with no runway known lands tail first on the pad.
    /// </para>
    /// <para>
    /// No design says how a ferry is staged, so the planet does: from one with <see cref="BoosterGravityMps2"/> or more (Earth, Venus)
    /// it stands on a booster (<see cref="FerryBooster"/>), dropped at <see cref="StageShare"/> of the climb. The booster slips back
    /// and aside from the ferry and flies on along its own arc, its plume dying, while the ferry lights its own engines after
    /// <see cref="StageGapShare"/>. A winged ferry's falls to the ground; a tower's turns back and is caught too
    /// (<see cref="BoosterReturnShare"/>). From a lighter body (Mars, Luna, an asteroid) the ferry goes up in one stage, and rises
    /// further and more steeply before it turns over, having little weight to hold up.
    /// </para>
    /// </summary>
    public static class SpaceportFerryFlight
    {
        /// <summary>Share of each leg (in or out) spent standing on the pad: before liftoff, and after touchdown.</summary>
        public const double PadShare = 0.05;

        /// <summary>Share of each leg between the gate and the docking point (the approach in, the departure out).</summary>
        public const double ApproachShare = 0.15;

        /// <summary>Share of a leg flown between the pad and the gate.</summary>
        public const double HopShare = 1 - PadShare - ApproachShare;

        /// <summary>How far the gate is from the docking point, in ferry lengths (less when the ship is that low).</summary>
        public const double GateLengths = 20;

        /// <summary>Surface gravity from which a ferry is launched on a booster, m/s^2: between Mars (3.7) and Venus (8.9).</summary>
        public const double BoosterGravityMps2 = 5;

        /// <summary>Share of the climb at which the booster is dropped.</summary>
        public const double StageShare = 0.3;

        /// <summary>Share of the climb between dropping the booster and the ferry's own engines lighting.</summary>
        public const double StageGapShare = 0.012;

        /// <summary>Share of the climb the dropped booster takes to fall to the ground (faded out by then).</summary>
        public const double BoosterFallShare = 0.35;

        /// <summary>Share of the climb over which the dropped booster's plume dies.</summary>
        public const double BoosterBurnoutShare = 0.03;

        /// <summary>Share of the climb over which the dropped booster goes from drifting back beside the ferry (so the parting is seen by a
        /// camera on the ferry) to falling on its own.</summary>
        public const double BoosterPartShare = 0.2;

        /// <summary>How fast the dropped booster drifts back from the ferry once it is clear, ferry lengths per whole climb.</summary>
        public const double BoosterDrift = 300;

        /// <summary>Share of the climb over which it gathers that speed, from none.</summary>
        const double BoosterEaseShare = 0.003;

        /// <summary>How far it drifts aside, as a share of how far back.</summary>
        const double BoosterAside = 0.25;

        /// <summary>Share of the climb a tower's booster takes to fly back to the arms, and is then held in them before it fades out.</summary>
        public const double BoosterReturnShare = 0.36, BoosterHeldShare = 0.1;

        /// <summary>From the ferry's middle back to its booster's, in ferry lengths.</summary>
        public const double BoosterOffset = 0.5 + SpaceportShuttle.BoosterLengths / 2;

        /// <summary>How high over the pad the tower holds a caught ferry's middle, ferry lengths: where it stands on its booster.</summary>
        public const double CatchLengths = 0.5 + SpaceportShuttle.BoosterLengths;

        /// <summary>How high it holds a caught booster's middle: by its top, at the same arms.</summary>
        public const double BoosterCatchLengths = 1.65;

        /// <summary>True when a ferry is launched on a booster from a planet of this surface gravity.</summary>
        public static bool HasBooster(double gravityMps2) => gravityMps2 >= BoosterGravityMps2;

        // 0 for a body with next to no weight, 1 from Venus' or Earth's.
        static double Heavy(in FerryRoute route) => CargoShuttle.Smooth((route.GravityMps2 - 1) / 7);

        /// <summary>Share of the climb flown straight up along the pad's normal (of the way down, along the final approach): longer the
        /// lighter the body.</summary>
        public static double VerticalShare(in FerryRoute route) => 0.16 - 0.08 * Heavy(route);

        /// <summary>Share of the climb, at its end, flown out from the planet into the gate, all the way round done.</summary>
        public const double RadialShare = 0.12;

        /// <summary>Share of the climb at which the main engines cut (they fade out over <see cref="CutoffFadeShare"/>).</summary>
        public const double CutoffShare = 0.7;

        /// <summary>Share of the climb over which the plume dies after cutoff.</summary>
        public const double CutoffFadeShare = 0.12;

        /// <summary>Share of the way down at which a ferry landing tail first starts to flip.</summary>
        public const double FlipStartShare = 0.45;

        /// <summary>Share of the way down by which it is tail first, its landing burn lit.</summary>
        public const double FlipEndShare = 0.6;

        /// <summary>A winged ferry's touchdown speed, m/s, and how long it rolls, s (it stops 420 m on). Less on a body too small for it.</summary>
        public const double TouchdownMps = 70, RollS = 12;

        // How it slows down the final approach, m/s^2; how steep the approach is, and how far out its flare starts, m.
        const double FinalMps2 = 1.2, FinalSlope = 0.2, FlareM = 250;

        // A winged ferry's middle above its wheels, ferry lengths.
        const double WheelsLengths = 0.12;

        // How long the climb takes, and the way down, seconds.
        static double ClimbS => CargoShuttle.VisitorRoundTripS * Arrive * HopShare;
        static double DescentS => CargoShuttle.VisitorRoundTripS * (1 - Leave) * HopShare;

        static double Arrive => CargoShuttle.VisitorArriveShare;

        static double Leave => CargoShuttle.VisitorLeaveShare;

        /// <summary>True when a ferry on <paramref name="route"/> glides home to a runway.</summary>
        public static bool Glides(in FerryRoute route) => route.Style == SpaceportStyle.Runway && route.StripAlong != (0, 0, 0);

        // A point over the pad, lengths ferry lengths up its normal.
        static (double X, double Y, double Z) OverPad(in FerryRoute route, double lengths)
            => CargoShuttle.Add3(route.Pad, CargoShuttle.Scale(route.PadUp, lengths * route.LengthM));

        // Where the ferry's middle is as it stands on the pad: on its tail, or on top of its booster.
        static (double X, double Y, double Z) Standing(in FerryRoute route) => OverPad(route, HasBooster(route.GravityMps2) ? CatchLengths : 0.5);

        /// <summary>
        /// The gate of <paramref name="route"/>: <see cref="GateLengths"/> ferry lengths from the docking point toward the planet's
        /// centre over the map's plane (no nearer the ground than half the dock's height), where the climb hands over to the approach.
        /// </summary>
        public static (double X, double Y, double Z) Gate(in FerryRoute route)
        {
            var dock = route.Dock;
            double dx = route.Centre.X - dock.X, dy = route.Centre.Y - dock.Y;
            double flat = Math.Sqrt(dx * dx + dy * dy);
            double height = CargoShuttle.Length(CargoShuttle.Sub(dock, route.Centre)) - route.RadiusM;
            double reach = Math.Clamp(Math.Min(GateLengths * route.LengthM, 0.5 * height), 0, flat);
            return flat > 1e-9 ? (dock.X + dx / flat * reach, dock.Y + dy / flat * reach, dock.Z) : dock;
        }

        /// <summary>The stage a ferry is in at <paramref name="phase"/> (0..1, wrapped) of its round trip.</summary>
        public static FerryStage StageAt(double phase)
        {
            phase = double.IsFinite(phase) ? phase - Math.Floor(phase) : 0;
            if (phase < Arrive)
            {
                double c = phase / Arrive;
                return c < PadShare ? FerryStage.OnPad : c < PadShare + HopShare ? FerryStage.Ascent : FerryStage.Approach;
            }
            if (phase < Leave)
                return FerryStage.Docked;
            double d = (phase - Leave) / (1 - Leave);
            return d < ApproachShare ? FerryStage.Departure : d < ApproachShare + HopShare ? FerryStage.Descent : FerryStage.Landed;
        }

        /// <summary>
        /// The ferry at <paramref name="phase"/> (0..1, wrapped) of its round trip along <paramref name="route"/>. Every stage meets
        /// the next at the same place and heading, so it is drawn without a jump at any zoom.
        /// </summary>
        public static FerryPose Pose(double phase, in FerryRoute route) => Pose(phase, phase, route);

        /// <summary>
        /// The ferry at <paramref name="phase"/> of a round trip it has flown <paramref name="now"/> of, the ends of
        /// <paramref name="route"/> as they are now: where over the ground it was (its exhaust trail), not where it would be on a path
        /// to where the ship has got to since. The two in the same leg.
        /// </summary>
        public static FerryPose Pose(double phase, double now, in FerryRoute route)
        {
            var pose = Flight(phase, now, route);
            double heat = ReentryHeat(phase, route);
            return heat > 0 ? pose with { Heat = heat } : pose;
        }

        static FerryPose Flight(double phase, double now, in FerryRoute route)
        {
            phase = double.IsFinite(phase) ? phase - Math.Floor(phase) : 0;
            now = double.IsFinite(now) ? now - Math.Floor(now) : 0;
            var gate = Gate(route);
            var lane = (0.0, 0.0, route.LaneM);
            var gateIn = CargoShuttle.Add3(gate, lane);
            var gateOut = CargoShuttle.Sub(gate, lane);
            var dockIn = CargoShuttle.Add3(route.Dock, lane);
            var dockOut = CargoShuttle.Sub(route.Dock, lane);
            var inbound = CargoShuttle.Unit(CargoShuttle.Sub(route.Dock, gate), Unit(CargoShuttle.Sub(route.Dock, route.Centre)));
            var outbound = Neg(inbound);
            double length = route.LengthM;

            if (phase < Arrive)
            {
                double c = phase / Arrive;
                var up = new Track(route, gateIn, Standing(route), (now / Arrive - PadShare) / HopShare, ClimbS, false);
                if (c < PadShare)
                {
                    // Standing on the pad: fading in over its first third there, then its engines lighting.
                    double u = c / PadShare;
                    double alpha = CargoShuttle.Smooth(u / 0.3);
                    double thrust = CargoShuttle.Smooth((u - 0.3) / 0.7);
                    return WithBooster(Make(Standing(route), route.PadUp, FerryStage.OnPad, thrust, alpha, 0, route), 0, up);
                }
                if (c < PadShare + HopShare)
                {
                    double s = (c - PadShare) / HopShare;
                    var at = up.At(s);
                    var heading = Toward(up.Along(s), Out(at, route), Coasting(s));
                    double thrust = 1 - CargoShuttle.Smooth((s - CutoffShare) / CutoffFadeShare);
                    if (s >= StageShare && HasBooster(route.GravityMps2))
                        thrust *= CargoShuttle.Smooth((s - StageShare - StageGapShare) / StageGapShare);
                    return WithBooster(Make(at, heading, FerryStage.Ascent, thrust, 1, CargoShuttle.Smooth(s), route), s, up);
                }
                double t = (c - PadShare - HopShare) / ApproachShare;
                var (legAt, tangent, routed) = CargoShuttle.Leg(gateIn, dockIn, 1 - (1 - t) * (1 - t), route.Hull, true, length);
                return Make(legAt, routed ? Pitched(inbound, tangent, legAt, gateIn, dockIn, length) : inbound, FerryStage.Approach, 0, 1, 1, route);
            }
            if (phase < Leave)
            {
                var (heldAt, heldHeading) = CargoShuttle.VisitorPose(phase, gate, route.Dock, route.LaneM, route.Hull, length);
                return Make(heldAt, heldHeading, FerryStage.Docked, 0, 1, 1, route);
            }
            double d = (phase - Leave) / (1 - Leave);
            if (d < ApproachShare)
            {
                double t = d / ApproachShare;
                var (legAt, tangent, routed) = CargoShuttle.Leg(dockOut, gateOut, t * t, route.Hull, false, length);
                return Make(legAt, routed ? Pitched(outbound, tangent, legAt, dockOut, gateOut, length) : outbound, FerryStage.Departure, 0, 1, 1, route);
            }

            // The way down: s from the gate's 1 to the ground's 0 (under 0 once it is down).
            double Down(double share) => 1 - ((share - Leave) / (1 - Leave) - ApproachShare) / HopShare;
            bool glides = Glides(route);
            var home = glides ? CargoShuttle.Add3(route.Strip, CargoShuttle.Scale(route.PadUp, WheelsLengths * length))
                : OverPad(route, route.Style == SpaceportStyle.CatchTower ? CatchLengths : 0.5);
            var down = new Track(route, gateOut, home, Down(now), -DescentS, glides);
            if (d < ApproachShare + HopShare)
            {
                double s = Down(phase), q = 1 - s;
                var at = down.At(s);
                if (route.Atmosphere)
                    at = down.ReentryAt(s);
                if (glides)
                {
                    var (nose, top) = down.Glide(s);
                    return Make(at, nose, FerryStage.Descent, 0, 1, CargoShuttle.Smooth(s), route) with { Up = top };
                }
                var travel = Toward(Neg(down.Along(s)), Neg(Out(at, route)), Coasting(s));
                if (route.Atmosphere)
                    return Make(at, BellyNose(down, s, at, travel, route), FerryStage.Descent, BellyThrust(q), 1, CargoShuttle.Smooth(s), route)
                        with { Up = BellyTop(down, s, at, BellyNose(down, s, at, travel, route), route) };
                var heading = travel;
                if (q >= FlipEndShare)
                    heading = Neg(travel);
                else if (q > FlipStartShare)
                {
                    // Flipping tail first: the nose swings up away from the planet, through square to the way it falls.
                    double a = Math.PI * CargoShuttle.Smooth((q - FlipStartShare) / (FlipEndShare - FlipStartShare));
                    var across = Across(Out(at, route), travel);
                    heading = CargoShuttle.Unit(CargoShuttle.Add3(CargoShuttle.Scale(travel, Math.Cos(a)), CargoShuttle.Scale(across, Math.Sin(a))), travel);
                }
                double thrust = CargoShuttle.Smooth((q - FlipEndShare) / 0.05);
                return Make(at, heading, FerryStage.Descent, thrust, 1, CargoShuttle.Smooth(s), route);
            }
            {
                // Down: rolling out, or the landing burn dying; it fades out (towed into the hangar) over the second half.
                double u = (d - ApproachShare - HopShare) / PadShare;
                double alpha = 1 - CargoShuttle.Smooth((u - 0.5) / 0.5);
                if (!glides)
                    return Make(home, route.PadUp, FerryStage.Landed, 1 - CargoShuttle.Smooth(u / 0.05), alpha, 0, route);
                double rolled = u * PadShare * CargoShuttle.VisitorRoundTripS * (1 - Leave);
                var (at, nose, top) = down.Roll(rolled);
                return Make(at, nose, FerryStage.Landed, 0, alpha, 0, route) with { Up = top };
            }
        }

        // How far the nose has turned from the curve to the ship, the engines cut (0 at CutoffShare, 1 from RadialShare before the gate).
        static double Coasting(double s) => CargoShuttle.Smooth((s - CutoffShare) / (1 - RadialShare - CutoffShare));

        // 0 to 1 with no jump in speed or in how it changes.
        static double Smoother(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * t * (t * (6 * t - 15) + 10);
        }

        // The ferry's pose with its booster at s of the climb: under it up to StageShare, then on its own.
        static FerryPose WithBooster(in FerryPose pose, double s, in Track track)
        {
            var route = track.Route;
            bool returns = route.Style == SpaceportStyle.CatchTower;
            double gone = StageShare + (returns ? BoosterReturnShare + BoosterHeldShare : BoosterFallShare);
            if (!HasBooster(route.GravityMps2) || s >= gone)
                return pose;
            double behind = -BoosterOffset * route.LengthM;
            if (s < StageShare)
                return pose with
                {
                    Booster = new FerryBooster(CargoShuttle.Add3(pose.At, CargoShuttle.Scale(pose.Heading, behind)), pose.Heading, pose.Up,
                        true, pose.Thrust, pose.Alpha),
                };
            const double step = 1e-4;
            double u = s - StageShare;
            var plane = track.PlaneAt(StageShare);
            var (radius, turn) = track.Climb(StageShare, plane);
            var (radius0, turn0) = track.Climb(StageShare - step, plane);
            double rising = (radius - radius0) / step, turning = (turn - turn0) / step;
            var dropped = track.Along(StageShare);
            // Its own middle at the drop, round the planet's centre as the ferry's.
            var middle = CargoShuttle.Sub(CargoShuttle.Add3(track.At(StageShare), CargoShuttle.Scale(dropped, behind)), route.Centre);
            radius = CargoShuttle.Length(middle);
            turn = Math.Atan2(Dot(middle, plane.Across), Dot(middle, plane.Out));

            double r, round, tip, thrust = 1 - CargoShuttle.Smooth(u / BoosterBurnoutShare), alpha = 1;
            if (returns)
            {
                // Back up and over to the pad, all the way round done a little before it is down between the arms.
                double x = Math.Min(1, u / BoosterReturnShare);
                double held = CargoShuttle.Length(CargoShuttle.Sub(OverPad(route, BoosterCatchLengths), route.Centre));
                const double overhead = 0.8;
                r = ToRest(radius, rising * BoosterReturnShare, held, x);
                round = ToRest(turn, turning * overhead * BoosterReturnShare, 0, Math.Min(1, x / overhead));
                // Leaning back the way it came for the burn that turns it round, then upright.
                double lean = Math.Atan2(turning * radius, rising);
                tip = (-1.3 - lean) * CargoShuttle.Smooth((x - 0.02) / 0.18) + 1.3 * CargoShuttle.Smooth((x - 0.45) / 0.25) + round - turn;
                thrust += CargoShuttle.Smooth((x - 0.2) / 0.03) * (1 - CargoShuttle.Smooth((x - 0.34) / 0.03))
                    + CargoShuttle.Smooth((x - 0.86) / 0.03) * (1 - CargoShuttle.Smooth((x - 0.995) / 0.005));
                alpha = 1 - CargoShuttle.Smooth((u - BoosterReturnShare - 0.5 * BoosterHeldShare) / (0.5 * BoosterHeldShare));
            }
            else
            {
                // The pull that brings it down to the ground in BoosterFallShare, whatever height it was dropped at.
                double pull = 2 * (radius - track.GroundM + rising * BoosterFallShare) / (BoosterFallShare * BoosterFallShare);
                r = radius + rising * u - 0.5 * pull * u * u;
                round = turn + turning * u;
                // It goes on turning over as its arc does, up and over and down.
                double Lean(double v) => Math.Atan2(turning * radius, rising - pull * v);
                tip = Lean(u) - Lean(0) + turning * u;
                alpha = 1 - CargoShuttle.Smooth((u / BoosterFallShare - 0.75) / 0.25);
            }
            // Beside the ferry at first, slipping back and aside from rest, so the parting is seen by a camera on the ferry.
            double slip = BoosterDrift * u * u / (u + BoosterEaseShare) * route.LengthM;
            var beside = CargoShuttle.Add3(pose.At, CargoShuttle.Scale(dropped, behind - slip));
            beside = CargoShuttle.Sub(beside, CargoShuttle.Scale(pose.Up, BoosterAside * slip));
            var at = CargoShuttle.Lerp(beside, plane.At(r, round, route.Centre), Smoother(u / BoosterPartShare));
            // Nose and top together about the climb plane's axis, from the attitude it was let go in.
            var axis = Cross(plane.Out, plane.Across);
            return pose with
            {
                Booster = new FerryBooster(at, Turned(dropped, axis, tip), Turned(UpFor(dropped, route.PadNorth), axis, tip), false,
                    Math.Clamp(thrust, 0, 1), alpha),
            };
        }

        // From a at speed v (per whole) to rest at b, at t of the way (a cubic).
        static double ToRest(double a, double v, double b, double t)
        {
            double left = (1 - t) * (1 - t);
            return a * (1 + 2 * t) * left + v * t * left + b * t * t * (3 - 2 * t);
        }

        // The plane a climb is flown in, round the planet's centre: out through its foot (Out, unit, R0 metres), across from there toward
        // its aim (Across, unit), the aim's distance (R1) and how far round it is (Angle).
        readonly record struct ClimbPlane((double X, double Y, double Z) Out, (double X, double Y, double Z) Across, double R0, double R1, double Angle)
        {
            public (double X, double Y, double Z) At(double radius, double turn, (double X, double Y, double Z) centre)
                => CargoShuttle.Add3(centre, CargoShuttle.Add3(CargoShuttle.Scale(Out, radius * Math.Cos(turn)), CargoShuttle.Scale(Across, radius * Math.Sin(turn))));
        }

        /// <summary>
        /// One climb from the ground to the ship, or one way down (flown backwards, s falling from 1 to 0, its time negative): a curve
        /// of s (0 on the ground, 1 at the gate) that is the same all through the flight as seen from the ground, though the ship,
        /// and the frame everything is given in, moves on meanwhile.
        /// </summary>
        readonly struct Track
        {
            public readonly FerryRoute Route;
            readonly (double X, double Y, double Z) _gate, _home, _axis, _back;
            // The share flown now, how long the whole takes, how far round the planet the ship goes in a second.
            readonly double _now, _seconds, _turnRate, _gateM;
            // A final approach along a runway, and how much smaller than full size it is.
            readonly bool _glides;
            readonly double _size;

            public Track(in FerryRoute route, (double X, double Y, double Z) gate, (double X, double Y, double Z) home, double now, double seconds, bool glides)
            {
                Route = route;
                _gate = gate;
                _home = home;
                _now = now;
                _seconds = seconds;
                _glides = glides;
                _gateM = CargoShuttle.Length(CargoShuttle.Sub(gate, route.Dock));
                var arm = CargoShuttle.Sub(route.Dock, route.Centre);
                var turn = CargoShuttle.Scale(Cross(arm, route.ShipVelocityMps), 1 / Math.Max(1, Dot(arm, arm)));
                _turnRate = CargoShuttle.Length(turn);
                _axis = CargoShuttle.Unit(turn, (0, 0, 1));
                _back = default;
                _size = 1;
                if (!glides)
                    return;
                // Landing away from where it came: the runway's end on the ship's side.
                var out_ = Unit(CargoShuttle.Sub(home, route.Centre));
                var along = Across(route.StripAlong, out_);
                _back = Dot(CargoShuttle.Sub(AimAt(0), home), along) >= 0 ? along : Neg(along);
                double far = FinalM(1);
                _size = Math.Min(1, Math.Min(0.15 * GroundM, 0.25 * Math.Max(0, CargoShuttle.Length(CargoShuttle.Sub(gate, route.Centre)) - GroundM) / FinalSlope) / far);
                // It stops as far past the runway's middle as it came down short of it.
                _home = CargoShuttle.Add3(home, CargoShuttle.Scale(_back, 0.25 * TouchdownMps * RollS * _size));
            }

            /// <summary>The curve's foot from the planet's centre, metres.</summary>
            public double GroundM => CargoShuttle.Length(CargoShuttle.Sub(_home, Route.Centre));

            /// <summary>
            /// Where the ferry is flying to at <paramref name="s"/>: where the ship will be at the end (was at the start of the way
            /// down) while the engines burn, and from their cutoff on nearer and nearer to where the ship is by then.
            /// </summary>
            (double X, double Y, double Z) AimAt(double s)
            {
                double ahead = _seconds * ((1 - s) * (1 - Smoother((s - CutoffShare) / (1 - CutoffShare))) + s - _now);
                return CargoShuttle.Add3(Route.Centre, Rotated(CargoShuttle.Sub(_gate, Route.Centre), _axis, _turnRate * ahead));
            }

            public ClimbPlane PlaneAt(double s)
            {
                var from = CargoShuttle.Sub(_glides ? OnFinal(FinalM(s) * _size) : _home, Route.Centre);
                var to = CargoShuttle.Sub(AimAt(s), Route.Centre);
                var a = Unit(from);
                var b = Unit(to);
                double cos = Math.Clamp(Dot(a, b), -1, 1);
                var across = CargoShuttle.Sub(b, CargoShuttle.Scale(a, cos));
                if (CargoShuttle.Length(across) < 1e-9)
                    across = CargoShuttle.Sub(Route.PadNorth, CargoShuttle.Scale(a, Dot(Route.PadNorth, a)));
                return new ClimbPlane(a, CargoShuttle.Unit(across, Square(a)), CargoShuttle.Length(from), CargoShuttle.Length(to), Math.Acos(cos));
            }

            public (double X, double Y, double Z) At(double s)
            {
                s = Math.Clamp(s, 0, 1);
                var plane = PlaneAt(s);
                if (!(plane.R0 > 0) || !(plane.R1 > 0))
                    return CargoShuttle.Lerp(_home, _gate, s);
                var (radius, turn) = Climb(s, plane);
                return plane.At(radius, turn, Route.Centre);
            }

            // How far from the planet's centre and how far round it from the curve's foot the climb is at s. The height is a cubic from rest
            // to the aim's, rising at the end as fast as the approach starts (ApproachShare: its first metres at twice the gate's distance
            // over its time). The way round starts after VerticalShare and is done RadialShare before the end, in two parts: the kick, about
            // as far as the climb is high (so it leans over at the same pace however far the ship is), and the run, the rest, which gathers
            // speed late. A final approach is all there is up to VerticalShare.
            public (double Radius, double Turn) Climb(double s, in ClimbPlane plane)
            {
                double vertical = VerticalShare(Route), begins = _glides ? vertical : 0;
                double height = plane.R1 - plane.R0;
                double t = Math.Clamp((s - begins) / (1 - begins), 0, 1);
                double m = height > 1e-6 ? Math.Clamp(2 * _gateM / ApproachShare * HopShare / height, 0, 3) * (1 - begins) : 0;
                double rise = t * t * (3 - 2 * t) + m * (t * t * t - t * t);

                double w = Math.Clamp((s - vertical) / (1 - vertical - RadialShare), 0, 1);
                double run = w * w * w * w * w * w * (84 + w * (-216 + w * (189 - 56 * w)));
                double range = plane.Angle * plane.R0;
                double kickM = (0.8 + 0.7 * Heavy(Route)) * Math.Max(0, height);
                double kickShare = kickM + range > 0 ? kickM / (kickM + range) : 0;
                return (plane.R0 + height * rise, plane.Angle * (kickShare * Smoother(w) + (1 - kickShare) * run));
            }

            /// <summary>The curve's direction at <paramref name="s"/>, toward the gate (unit); on a pad exactly its normal.</summary>
            public (double X, double Y, double Z) Along(double s)
            {
                const double step = 1e-5;
                var along = CargoShuttle.Unit(CargoShuttle.Sub(Path(s + step), Path(s - step)), Out(Path(s), Route));
                return _glides ? along : Toward(Route.PadUp, along, CargoShuttle.Smooth(s / VerticalShare(Route)));
            }

            /// <summary>Where the ferry is at s: the climb's curve, or on the way down through air the reentry arc.</summary>
            (double X, double Y, double Z) Path(double s) => Route.Atmosphere && _seconds < 0 ? ReentryAt(s) : At(s);

            public (double X, double Y, double Z) PathAt(double s) => Path(Math.Clamp(s, 0, 1));

            /// <summary>Share of the way down (s) below which the reentry arc has joined the old final approach or catch.</summary>
            public const double ReentryJoinShare = 0.2;

            /// <summary>How far round the planet, radians, the shallow reentry corridor reaches uprange of the site when the ship is
            /// nearer overhead than that.</summary>
            public const double ReentrySweepRad = 1.45;

            /// <summary>
            /// The way down through air at s (1 at the gate, 0 at the site): from the gate it swings uprange round the planet, staying
            /// high, then comes back along a long shallow corridor, losing height slowly, and joins the old path below
            /// <see cref="ReentryJoinShare"/> so the runway approach or the catch is unchanged.
            /// </summary>
            public (double X, double Y, double Z) ReentryAt(double s)
            {
                s = Math.Clamp(s, 0, 1);
                var baseAt = At(s);
                // A winged ferry joins the old path only once that path is the shallow final approach (up to VerticalShare);
                // higher up the old path is still a steep drop, and joining it there dives and pulls up.
                double join = _glides ? Math.Min(ReentryJoinShare, VerticalShare(Route)) : ReentryJoinShare;
                if (s <= join)
                    return baseAt;
                var gate = At(1);
                var foot = At(join);
                var c = Route.Centre;
                var g = CargoShuttle.Sub(gate, c);
                var f = CargoShuttle.Sub(foot, c);
                double rg = CargoShuttle.Length(g), rf = CargoShuttle.Length(f);
                if (!(rg > 0) || !(rf > 0))
                    return baseAt;
                var eg = CargoShuttle.Scale(g, 1 / rg);
                var ef = CargoShuttle.Scale(f, 1 / rf);
                double cos = Math.Clamp(Dot(ef, eg), -1, 1);
                var side = CargoShuttle.Sub(eg, CargoShuttle.Scale(ef, cos));
                if (CargoShuttle.Length(side) < 1e-6)
                {
                    // The gate is overhead the site: sweep out along the runway's approach, else the pad's north.
                    // Out along the runway's approach, so the corridor comes back from the side the final approach is on.
                    var hint = _glides ? _back : Route.PadNorth;
                    side = CargoShuttle.Sub(hint, CargoShuttle.Scale(ef, Dot(hint, ef)));
                    if (CargoShuttle.Length(side) < 1e-6)
                        side = Square(ef);
                }
                var across = CargoShuttle.Unit(side, Square(ef));
                double gateAngle = Math.Atan2(Dot(eg, across), Dot(ef, eg));
                if (gateAngle < 0)
                    gateAngle = -gateAngle;
                double t = (s - join) / (1 - join); // 0 at the join, 1 at the gate
                // Uprange of both ends in the middle of the way down, so even a ship overhead gives a long corridor.
                double extra = Math.Max(0, ReentrySweepRad - gateAngle);
                // Sweep out on the side the final approach is flown from, so the corridor comes back that way
                // instead of crossing the site and diving past it. Zero at both ends, so the gate and the join stay put.
                double sweepSign = 1;
                if (_glides)
                {
                    var approach = CargoShuttle.Sub(_back, CargoShuttle.Scale(ef, Dot(_back, ef)));
                    if (CargoShuttle.Length(approach) > 1e-6)
                        sweepSign = Dot(across, CargoShuttle.Unit(approach, across));
                }
                double angle = gateAngle * Smoother(t) + sweepSign * extra * Math.Pow(Math.Max(0, Math.Sin(Math.PI * t)), 1.15);
                // High while it swings out and along the corridor, then down to the join.
                double radius = rg + (rf - rg) * Math.Pow(Math.Max(0, 1 - Smoother(t)), 1.6);
                // Never under the old path, which is already above the ground and coming down: no dip and climb back at the join.
                radius = Math.Max(radius, CargoShuttle.Length(CargoShuttle.Sub(baseAt, c)));
                radius = Math.Max(radius, Route.RadiusM + 0.002 * Route.RadiusM);
                var dir = CargoShuttle.Add3(CargoShuttle.Scale(ef, Math.Cos(angle)), CargoShuttle.Scale(across, Math.Sin(angle)));
                var arc = CargoShuttle.Add3(c, CargoShuttle.Scale(dir, radius));
                // Where the corridor reaches past the gate and comes back, the ferry turns round: bulge the arc out of its plane
                // there, so it flies a rounded hook rather than stopping and reversing on the spot.
                if (extra > 0)
                {
                    var normal = CargoShuttle.Unit(Cross(ef, across), Square(ef));
                    double hook = Math.Sin(Math.PI * t);
                    var bent = CargoShuttle.Add3(arc, CargoShuttle.Scale(normal, 0.45 * extra * rg * hook * hook));
                    // Same height as before the hook: only its direction round the planet moves.
                    arc = CargoShuttle.Add3(c, CargoShuttle.Scale(Unit(CargoShuttle.Sub(bent, c)), radius));
                }
                // Ease off the old path just above the join so the direction does not kink.
                double w = Smoother((s - join) / 0.06);
                return CargoShuttle.Lerp(baseAt, arc, w);
            }

            // ---- landing on a runway ----

            // How far out along the final approach the ferry is at s, metres (full size): from its touchdown speed, faster the farther out,
            // and once it has turned off it no farther than it coasts to rest.
            double FinalM(double s)
            {
                double whole = Math.Abs(_seconds), all = VerticalShare(Route) * whole, t = s * whole;
                if (t <= all)
                    return TouchdownMps * t + 0.5 * FinalMps2 * t * t;
                double fades = 1.5 * all, u = Math.Min(1, (t - all) / fades);
                return TouchdownMps * all + 0.5 * FinalMps2 * all * all + (TouchdownMps + FinalMps2 * all) * fades * (u - 0.5 * u * u);
            }

            // The point x metres back up the approach from the touchdown (under 0: past it on the runway), flaring to level at the ground.
            (double X, double Y, double Z) OnFinal(double x)
            {
                var foot = CargoShuttle.Sub(_home, Route.Centre);
                double r = CargoShuttle.Length(foot), round = x / r;
                double up = x > 0 ? FinalSlope * x * x / (x + FlareM * _size) : 0;
                var out_ = Unit(foot);
                return CargoShuttle.Add3(Route.Centre, CargoShuttle.Add3(CargoShuttle.Scale(out_, (r + up) * Math.Cos(round)),
                    CargoShuttle.Scale(_back, (r + up) * Math.Sin(round))));
            }

            // A winged ferry's nose at s of the way down: at first down toward the planet, as it left the ship, then along its way, held
            // up for its belly to take the air, and a little for the touchdown.
            (double X, double Y, double Z) GlideNose(double s)
            {
                // Local up where the ferry actually is: on the reentry arc through air, not the old steep path.
                var out_ = Out(Path(s), Route);
                var nose = Toward(Neg(Along(s)), Neg(out_), Coasting(s));
                bool air = Route.Atmosphere && _seconds < 0;
                double up = (air ? ReentryGlideAoA : 0.6) * CargoShuttle.Smooth((s - 0.2) / 0.15) * CargoShuttle.Smooth(((air ? 0.9 : 0.68) - s) / (air ? 0.12 : 0.1)) + FlareUp * (1 - CargoShuttle.Smooth(s / 0.02));
                return CargoShuttle.Unit(CargoShuttle.Add3(CargoShuttle.Scale(nose, Math.Cos(up)), CargoShuttle.Scale(Across(out_, nose), Math.Sin(up))), nose);
            }

            const double FlareUp = 0.1;

            // Through air, a winged ferry holds its nose about 40 degrees up off its way, belly to the airflow, from early on the way
            // down until it is on the final approach.
            (double X, double Y, double Z) ReentryGlideNose(double s)
            {
                var out_ = Out(Path(s), Route);
                var nose = Toward(Neg(Along(s)), Neg(out_), Coasting(s));
                double up = ReentryGlideAoA * CargoShuttle.Smooth((s - 0.2) / 0.12) * CargoShuttle.Smooth((0.985 - s) / 0.06)
                    + FlareUp * (1 - CargoShuttle.Smooth(s / 0.02));
                return CargoShuttle.Unit(CargoShuttle.Add3(CargoShuttle.Scale(nose, Math.Cos(up)), CargoShuttle.Scale(Across(out_, nose), Math.Sin(up))), nose);
            }

            /// <summary>A winged ferry's nose and top on the way down through air, wings level.</summary>
            public ((double X, double Y, double Z) Nose, (double X, double Y, double Z) Top) ReentryGlide(double s)
            {
                var nose = ReentryGlideNose(s);
                return (nose, Across(Out(Path(s), Route), nose));
            }

            // Wings level over the ground: local up square to the nose, or where the nose is near vertical (a hook's turn), the
            // runway's direction laid square to the nose, blended, so the roll never flips.
            (double X, double Y, double Z) LevelTop(double s, (double X, double Y, double Z) nose)
            {
                var radial = Out(Path(s), Route);
                var level = CargoShuttle.Sub(radial, CargoShuttle.Scale(nose, Dot(radial, nose)));
                double len = CargoShuttle.Length(level);
                var hint = _glides ? _back : Route.PadNorth;
                var flat = CargoShuttle.Sub(hint, CargoShuttle.Scale(nose, Dot(hint, nose)));
                if (len < 1e-9 || CargoShuttle.Length(flat) < 1e-9)
                    return Across(radial, nose);
                level = CargoShuttle.Scale(level, 1 / len);
                flat = CargoShuttle.Unit(flat, level);
                if (Dot(flat, level) < 0)
                    flat = Neg(flat);
                return CargoShuttle.Unit(CargoShuttle.Lerp(flat, level, CargoShuttle.Smooth(len / 0.35)), level);
            }

            // How far a ferry with its nose there must roll from the map's top (UpFor) to have its wings level over the ground.
            double RollToLevel(double s, (double X, double Y, double Z) nose)
            {
                var plain = UpFor(nose, Route.PadNorth);
                var level = Across(Out(Path(s), Route), nose);
                return Math.Atan2(Dot(Cross(plain, level), nose), Dot(plain, level));
            }

            /// <summary>A winged ferry's nose and top at <paramref name="s"/> of the way down: rolled wings level as it comes into the air,
            /// the one way round.</summary>
            public ((double X, double Y, double Z) Nose, (double X, double Y, double Z) Top) Glide(double s)
            {
                const double from = 0.7, to = 0.6;
                var nose = GlideNose(s);
                if (s <= to)
                    return (nose, Route.Atmosphere && _seconds < 0 ? LevelTop(s, nose) : Across(Out(At(s), Route), nose));
                var plain = UpFor(nose, Route.PadNorth);
                if (s >= from)
                    return (nose, plain);
                double middle = RollToLevel(0.5 * (from + to), GlideNose(0.5 * (from + to)));
                double roll = middle + Math.IEEERemainder(RollToLevel(s, nose) - middle, 2 * Math.PI);
                return (nose, Rotated(plain, nose, roll * CargoShuttle.Smooth((from - s) / (from - to))));
            }

            /// <summary>The ferry <paramref name="seconds"/> after its touchdown: rolling out along the runway, its nose coming down, then stopped.</summary>
            public ((double X, double Y, double Z) At, (double X, double Y, double Z) Nose, (double X, double Y, double Z) Top) Roll(double seconds)
            {
                double t = Math.Min(seconds, RollS);
                var at = OnFinal(-_size * TouchdownMps * (t - 0.5 * t * t / RollS));
                var out_ = Out(at, Route);
                double up = FlareUp * (1 - CargoShuttle.Smooth(t / (0.5 * RollS)));
                var ahead = Across(Neg(_back), out_);
                var nose = CargoShuttle.Add3(CargoShuttle.Scale(ahead, Math.Cos(up)), CargoShuttle.Scale(out_, Math.Sin(up)));
                return (at, nose, Across(out_, nose));
            }
        }

        /// <summary>A winged ferry's angle of attack through reentry, radians (about 40 degrees nose up).</summary>
        public const double ReentryGlideAoA = 40 * Math.PI / 180;

        /// <summary>A tower ferry's angle of attack in its belly flop, radians (about 65 degrees).</summary>
        public const double BellyFlopAoA = 65 * Math.PI / 180;

        // Nose of a ferry that does not glide (a tower's, or a winged one with no runway) on the way down through air: nose first as it
        // leaves the ship, then belly first at BellyFlopAoA through the reentry, then the flip to tail first for the landing burn.
        // The way the ferry is flying at s of the way down (unit, toward the ground end), from its path.
        static (double X, double Y, double Z) Motion(in Track down, double s)
            => CargoShuttle.Unit(CargoShuttle.Sub(down.PathAt(s - 1e-4), down.PathAt(s + 1e-4)), Neg(Out(down.PathAt(s), down.Route)));

        // Local up, square to `along`: the radial out, or where that is along `along`, the way to the site laid flat (a stable
        // choice, so it never flips as the ferry's way passes through the radial).
        static (double X, double Y, double Z) Lift((double X, double Y, double Z) at, (double X, double Y, double Z) along, in FerryRoute route)
        {
            var radial = Out(at, route);
            var lift = CargoShuttle.Sub(radial, CargoShuttle.Scale(along, Dot(radial, along)));
            double len = CargoShuttle.Length(lift);
            // A fixed horizontal direction at the site, to choose which way is "up" when the flight is radial.
            var hint = route.StripAlong != (0, 0, 0) ? route.StripAlong : route.PadNorth;
            var flat = CargoShuttle.Sub(hint, CargoShuttle.Scale(route.PadUp, Dot(hint, route.PadUp)));
            if (CargoShuttle.Length(flat) < 1e-6)
                flat = Square(route.PadUp);
            flat = CargoShuttle.Unit(flat, route.PadNorth);
            if (len < 1e-9)
                return flat;
            lift = CargoShuttle.Scale(lift, 1 / len);
            if (Dot(flat, lift) < 0)
                flat = Neg(flat);
            return CargoShuttle.Unit(CargoShuttle.Lerp(flat, lift, CargoShuttle.Smooth(len / 0.3)), lift);
        }

        static (double X, double Y, double Z) BellyNose(in Track down, double s, (double X, double Y, double Z) at,
            (double X, double Y, double Z) travel, in FerryRoute route)
        {
            double q = 1 - s;
            var motion = Motion(down, s);
            var up = Lift(at, motion, route);
            // Belly first only once it has turned from the ship to its way (coasting ends at s = 0.88).
            double flop = BellyFlopAoA * CargoShuttle.Smooth((q - 0.12) / 0.10) * (1 - CargoShuttle.Smooth((q - 0.62) / 0.1));
            var nose = CargoShuttle.Add3(CargoShuttle.Scale(motion, Math.Cos(flop)), CargoShuttle.Scale(up, Math.Sin(flop)));
            // The flip carries on from the belly flop, through nose up, to tail first.
            if (q > 0.72)
            {
                double a = Math.PI * CargoShuttle.Smooth((q - 0.72) / (FlipEndShare + 0.22 - 0.72));
                nose = CargoShuttle.Add3(CargoShuttle.Scale(motion, Math.Cos(a)), CargoShuttle.Scale(up, Math.Sin(a)));
            }
            nose = CargoShuttle.Unit(nose, motion);
            // Leaving the ship it still points straight down at the planet, as the departure left it.
            return Toward(nose, Neg(Out(at, route)), Coasting(s));
        }

        static double BellyThrust(double q) => CargoShuttle.Smooth((q - (FlipEndShare + 0.22)) / 0.05);

        // Top of a belly-first ferry: local up, square to the nose, so its tiled belly faces the airflow and the planet.
        static (double X, double Y, double Z) BellyTop(in Track down, double s, (double X, double Y, double Z) at,
            (double X, double Y, double Z) nose, in FerryRoute route)
        {
            // The map's own top, as the rest of the flight uses, so the roll never jumps.
            return UpFor(nose, route.PadNorth);
        }

        /// <summary>
        /// How hot a ferry's reentry plasma burns at <paramref name="phase"/> of its round trip, 0..1: only on the way down
        /// (<see cref="FerryStage.Descent"/>) through air (<see cref="FerryRoute.Atmosphere"/>), rising after it leaves the gate,
        /// peaking about half way down the shallow corridor and gone before the final approach or the landing burn. 0 on the climb,
        /// at the ship, on the pad and on airless worlds.
        /// </summary>
        public static double ReentryHeat(double phase, in FerryRoute route)
        {
            if (!route.Atmosphere)
                return 0;
            phase = double.IsFinite(phase) ? phase - Math.Floor(phase) : 0;
            if (phase < Leave || StageAt(phase) != FerryStage.Descent)
                return 0;
            double d = (phase - Leave) / (1 - Leave);
            double s = 1 - (d - ApproachShare) / HopShare;
            const double start = 0.92, end = 0.24;
            if (s >= start || s <= end)
                return 0;
            return DropPodDescent.HeatAt((start - s) / (start - end));
        }

        // A routed leg's heading: tipped up or down with its climb or drop (tangent, as CargoShuttle.Pose does), the tip easing in over
        // its first ferry length from a and out over its last to b, so it meets the climb and the dock level.
        static (double X, double Y, double Z) Pitched((double X, double Y, double Z) heading, (double X, double Y, double Z) tangent,
            (double X, double Y, double Z) at, (double X, double Y, double Z) a, (double X, double Y, double Z) b, double lengthM)
        {
            double k = 0.6 * CargoShuttle.Smooth(CargoShuttle.Length(CargoShuttle.Sub(at, a)) / lengthM)
                * CargoShuttle.Smooth(CargoShuttle.Length(CargoShuttle.Sub(at, b)) / lengthM);
            return CargoShuttle.Unit((heading.X, heading.Y, heading.Z + k * tangent.Z), heading);
        }

        static FerryPose Make((double X, double Y, double Z) at, (double X, double Y, double Z) heading, FerryStage stage, double thrust,
            double alpha, double shipWeight, in FerryRoute route)
        {
            heading = CargoShuttle.Unit(heading, (1, 0, 0));
            double altitude = CargoShuttle.Length(CargoShuttle.Sub(at, route.Centre)) - route.RadiusM;
            return new FerryPose(at, heading, UpFor(heading, route.PadNorth), stage, Math.Clamp(thrust, 0, 1), Math.Clamp(alpha, 0, 1),
                shipWeight, altitude);
        }

        /// <summary>
        /// The ferry's top for a nose along <paramref name="forward"/>: the map's +Z square to it, as a level ferry is drawn at the
        /// ship (<see cref="ModelMeshBuilder.AddPlaced(Mesh3D, double, double, double, (double X, double Y, double Z), double)"/>);
        /// with the nose near +Z (standing on a pad that faces out of the map) the pad's <paramref name="north"/> takes over smoothly.
        /// </summary>
        public static (double X, double Y, double Z) UpFor((double X, double Y, double Z) forward, (double X, double Y, double Z) north)
        {
            var z = (-forward.X * forward.Z, -forward.Y * forward.Z, 1 - forward.Z * forward.Z);
            double share = Math.Max(0, 1 - CargoShuttle.Length(z) / 0.35);
            var n = CargoShuttle.Sub(north, CargoShuttle.Scale(forward, Dot(north, forward)));
            return CargoShuttle.Unit(CargoShuttle.Add3(z, CargoShuttle.Scale(n, share)), Square(forward));
        }

        /// <summary>
        /// Writes <paramref name="model"/> (1 m long, nose +X, top +Z) turned to <paramref name="forward"/> and <paramref name="up"/>
        /// and scaled by <paramref name="scale"/> about the origin into <paramref name="into"/>, a copy of it made once
        /// (<see cref="Copy"/>), so a ferry drawn on its own costs no new mesh a frame. As
        /// <see cref="ModelMeshBuilder.AddPlaced(Mesh3D, double, double, double, (double X, double Y, double Z), (double X, double Y, double Z), double)"/>.
        /// </summary>
        public static void Orient(Mesh3D model, Mesh3D into, (double X, double Y, double Z) forward, (double X, double Y, double Z) up, double scale)
        {
            var f = forward;
            var side = CargoShuttle.Unit((up.Y * f.Z - up.Z * f.Y, up.Z * f.X - up.X * f.Z, up.X * f.Y - up.Y * f.X), Square(f));
            (double X, double Y, double Z) top = (f.Y * side.Z - f.Z * side.Y, f.Z * side.X - f.X * side.Z, f.X * side.Y - f.Y * side.X);
            var p = model.Points;
            var q = into.Points;
            for (int i = 0; i + 2 < p.Length; i += 3)
            {
                double x = p[i] * scale, y = p[i + 1] * scale, z = p[i + 2] * scale;
                q[i] = (float)(x * f.X + y * side.X + z * top.X);
                q[i + 1] = (float)(x * f.Y + y * side.Y + z * top.Y);
                q[i + 2] = (float)(x * f.Z + y * side.Z + z * top.Z);
            }
            var n = model.Normals;
            var m = into.Normals;
            for (int i = 0; i + 2 < n.Length; i += 3)
            {
                double x = n[i], y = n[i + 1], z = n[i + 2];
                m[i] = (float)(x * f.X + y * side.X + z * top.X);
                m[i + 1] = (float)(x * f.Y + y * side.Y + z * top.Y);
                m[i + 2] = (float)(x * f.Z + y * side.Z + z * top.Z);
            }
        }

        /// <summary>A copy of <paramref name="model"/> to <see cref="Orient"/> into (its own points and normals, the same triangles and parts).</summary>
        public static Mesh3D Copy(Mesh3D model) => new((float[])model.Points.Clone(), model.Triangles, (float[])model.Normals.Clone(), model.Parts) { Uvs = model.Uvs };

        static (double X, double Y, double Z) Neg((double X, double Y, double Z) v) => (-v.X, -v.Y, -v.Z);

        static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b)
            => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        static (double X, double Y, double Z) Unit((double X, double Y, double Z) v) => CargoShuttle.Unit(v, (0, 0, 1));

        // Straight up from the planet at a point.
        static (double X, double Y, double Z) Out((double X, double Y, double Z) at, in FerryRoute route) => Unit(CargoShuttle.Sub(at, route.Centre));

        // The part of v square to unit n, unit.
        static (double X, double Y, double Z) Across((double X, double Y, double Z) v, (double X, double Y, double Z) n)
            => CargoShuttle.Unit(CargoShuttle.Sub(v, CargoShuttle.Scale(n, Dot(v, n))), Square(n));

        // v turned by an angle about a unit axis, its length kept.
        static (double X, double Y, double Z) Rotated((double X, double Y, double Z) v, (double X, double Y, double Z) axis, double angle)
            => CargoShuttle.Add3(CargoShuttle.Add3(CargoShuttle.Scale(v, Math.Cos(angle)), CargoShuttle.Scale(Cross(axis, v), Math.Sin(angle))),
                CargoShuttle.Scale(axis, Dot(axis, v) * (1 - Math.Cos(angle))));

        static (double X, double Y, double Z) Turned((double X, double Y, double Z) v, (double X, double Y, double Z) axis, double angle)
            => CargoShuttle.Unit(Rotated(v, axis, angle), v);

        // Unit a turned a share of the way to unit b.
        static (double X, double Y, double Z) Toward((double X, double Y, double Z) a, (double X, double Y, double Z) b, double share)
        {
            var axis = Cross(a, b);
            double sin = CargoShuttle.Length(axis);
            if (sin < 1e-12)
                return share < 1 ? a : b;
            return Turned(a, CargoShuttle.Scale(axis, 1 / sin), share * Math.Atan2(sin, Dot(a, b)));
        }

        // Some unit vector square to unit v.
        static (double X, double Y, double Z) Square((double X, double Y, double Z) v)
            => Math.Abs(v.Z) < 0.9 ? CargoShuttle.Unit((-v.Y, v.X, 0), (1, 0, 0)) : CargoShuttle.Unit((0, -v.Z, v.Y), (0, 1, 0));
    }
}
