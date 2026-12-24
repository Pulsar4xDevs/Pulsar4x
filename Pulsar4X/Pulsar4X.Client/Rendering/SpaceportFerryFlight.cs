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

        /// <summary>The ship's velocity round the planet, m/s (<see cref="FerryGround.ShipVelocityMps"/>), in this frame's axes: the climb's
        /// far end moves by it, and the ferry with it, so its nose is turned by it (<see cref="SpaceportFerryFlight.ShipDriftShare"/>).</summary>
        public (double X, double Y, double Z) ShipVelocityMps { get; init; }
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

        /// <summary>The ship's velocity round the body now, m/s, world axes on the map's plane; zero when it is not in orbit of it.</summary>
        public Vector3 ShipVelocityMps { get; init; }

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
    /// The climb (<see cref="Hop"/>) is a gravity turn round the planet's centre: straight up off the pad along its normal
    /// (<see cref="VerticalShare"/>), a smooth kick over toward the ship, then mostly along the ground, gathering speed, the nose along
    /// its velocity; the last <see cref="RadialShare"/> is straight out from the planet into the gate, at the speed the approach starts
    /// with. The descent flies the same path the other way, nose first, flips tail first between <see cref="FlipStartShare"/> and
    /// <see cref="FlipEndShare"/> of the way down and lands on its landing burn, nose up along the pad's normal.
    /// </para>
    /// <para>
    /// No design says how a ferry is staged, so the planet does: from one with <see cref="BoosterGravityMps2"/> or more (Earth, Venus)
    /// it stands on a booster (<see cref="FerryBooster"/>), dropped at <see cref="StageShare"/> of the climb. The booster keeps the
    /// speed it had and falls back to the ground, nose along its arc, its plume dying, while the ferry lights its own engines after
    /// <see cref="StageGapShare"/>. From a lighter body (Mars, Luna, an asteroid) the ferry goes up in one stage, and rises further
    /// and more steeply before it turns over, having little weight to hold up. It always comes back alone.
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
        public const double GateLengths = 40;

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

        /// <summary>How fast the dropped booster drifts back from the ferry at first, ferry lengths per whole climb.</summary>
        public const double BoosterDrift = 300;

        /// <summary>From the ferry's middle back to its booster's, in ferry lengths.</summary>
        public const double BoosterOffset = 0.5 + SpaceportShuttle.BoosterLengths / 2;

        /// <summary>True when a ferry is launched on a booster from a planet of this surface gravity.</summary>
        public static bool HasBooster(double gravityMps2) => gravityMps2 >= BoosterGravityMps2;

        // 0 for a body with next to no weight, 1 from Venus' or Earth's.
        static double Heavy(in FerryRoute route) => CargoShuttle.Smooth((route.GravityMps2 - 1) / 7);

        /// <summary>Share of the climb flown straight up along the pad's normal: longer the lighter the body.</summary>
        public static double VerticalShare(in FerryRoute route) => 0.16 - 0.08 * Heavy(route);

        /// <summary>Share of the climb, at its end, flown straight out from the planet into the gate.</summary>
        public const double RadialShare = 0.12;

        /// <summary>Share of the climb at which the main engines cut (they fade out over <see cref="CutoffFadeShare"/>).</summary>
        public const double CutoffShare = 0.7;

        /// <summary>Share of the climb over which the plume dies after cutoff.</summary>
        public const double CutoffFadeShare = 0.12;

        // How long the climb takes, and the way down, seconds.
        static double ClimbS => CargoShuttle.VisitorRoundTripS * Arrive * HopShare;
        static double DescentS => CargoShuttle.VisitorRoundTripS * (1 - Leave) * HopShare;

        /// <summary>
        /// How much of the ship's own motion round the planet a ferry's nose takes in at <paramref name="s"/> of the climb: all of it to
        /// half way, where the ferry is seen moving over the ground, none from <see cref="RadialShare"/> before the gate, where it is
        /// seen moving toward the ship.
        /// </summary>
        public static double ShipDriftShare(double s) => 1 - CargoShuttle.Smooth((s - 0.5) / (0.5 - RadialShare));

        /// <summary>Share of the way down at which the ferry starts to flip tail first.</summary>
        public const double FlipStartShare = 0.45;

        /// <summary>Share of the way down by which it is tail first, its landing burn lit.</summary>
        public const double FlipEndShare = 0.6;

        // The climb starts with the ferry on top of its booster, when it has one.
        static FerryRoute Launch(in FerryRoute route)
            => HasBooster(route.GravityMps2)
                ? route with { Pad = CargoShuttle.Add3(route.Pad, CargoShuttle.Scale(route.PadUp, SpaceportShuttle.BoosterLengths * route.LengthM)) }
                : route;

        static double Arrive => CargoShuttle.VisitorArriveShare;

        static double Leave => CargoShuttle.VisitorLeaveShare;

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
        public static FerryPose Pose(double phase, in FerryRoute route)
        {
            phase = double.IsFinite(phase) ? phase - Math.Floor(phase) : 0;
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
                var launch = Launch(route);
                if (c < PadShare)
                {
                    // Standing on the pad: fading in over its first third there, then its engines lighting.
                    double u = c / PadShare;
                    double alpha = CargoShuttle.Smooth(u / 0.3);
                    double thrust = CargoShuttle.Smooth((u - 0.3) / 0.7);
                    return WithBooster(Make(launch.Pad, route.PadUp, FerryStage.OnPad, thrust, alpha, 0, route), 0, gateIn, launch);
                }
                if (c < PadShare + HopShare)
                {
                    double s = (c - PadShare) / HopShare;
                    var at = Hop(s, gateIn, launch);
                    var heading = s < VerticalShare(route) ? route.PadUp : HopDirection(s, gateIn, launch, ClimbS);
                    double thrust = 1 - CargoShuttle.Smooth((s - CutoffShare) / CutoffFadeShare);
                    if (s >= StageShare && HasBooster(route.GravityMps2))
                        thrust *= CargoShuttle.Smooth((s - StageShare - StageGapShare) / StageGapShare);
                    return WithBooster(Make(at, heading, FerryStage.Ascent, thrust, 1, CargoShuttle.Smooth(s), route), s, gateIn, launch);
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
            if (d < ApproachShare + HopShare)
            {
                // The way down: the climb's path backwards (s from the gate's 1 to the pad's 0).
                double q = (d - ApproachShare) / HopShare, s = 1 - q;
                var at = Hop(s, gateOut, route);
                var travel = s < VerticalShare(route) ? Neg(route.PadUp) : Neg(HopDirection(s, gateOut, route, -DescentS));
                var heading = travel;
                if (q >= FlipEndShare)
                    heading = Neg(travel);
                else if (q > FlipStartShare)
                {
                    // Flipping tail first: the nose swings up away from the planet, through square to the way it falls.
                    double a = Math.PI * CargoShuttle.Smooth((q - FlipStartShare) / (FlipEndShare - FlipStartShare));
                    var outward = Unit(CargoShuttle.Sub(at, route.Centre));
                    var across = CargoShuttle.Unit(CargoShuttle.Sub(outward, CargoShuttle.Scale(travel, Dot(outward, travel))), Square(travel));
                    heading = CargoShuttle.Unit(CargoShuttle.Add3(CargoShuttle.Scale(travel, Math.Cos(a)), CargoShuttle.Scale(across, Math.Sin(a))), travel);
                }
                double thrust = CargoShuttle.Smooth((q - FlipEndShare) / 0.05);
                return Make(at, heading, FerryStage.Descent, thrust, 1, CargoShuttle.Smooth(s), route);
            }
            {
                // Down: the landing burn dies, then the ferry fades out (rolled into the hangar) over the second half.
                double u = (d - ApproachShare - HopShare) / PadShare;
                double thrust = 1 - CargoShuttle.Smooth(u / 0.2);
                double alpha = 1 - CargoShuttle.Smooth((u - 0.5) / 0.5);
                return Make(route.Pad, route.PadUp, FerryStage.Landed, thrust, alpha, 0, route);
            }
        }

        // The ferry's pose with its booster at s of the climb: under it up to StageShare, then falling from where and as fast as it was.
        static FerryPose WithBooster(in FerryPose pose, double s, (double X, double Y, double Z) gate, in FerryRoute launch)
        {
            if (!HasBooster(launch.GravityMps2) || s >= StageShare + BoosterFallShare)
                return pose;
            double behind = -BoosterOffset * launch.LengthM;
            if (s < StageShare)
                return pose with
                {
                    Booster = new FerryBooster(CargoShuttle.Add3(pose.At, CargoShuttle.Scale(pose.Heading, behind)), pose.Heading, pose.Up,
                        true, pose.Thrust, pose.Alpha),
                };
            const double step = 1e-4;
            var plane = PlaneOf(gate, launch);
            var (radius, turn) = Climb(StageShare, plane, gate, launch);
            var (radius0, turn0) = Climb(StageShare - step, plane, gate, launch);
            double rising = (radius - radius0) / step, turning = (turn - turn0) / step;
            // The pull that brings it down to the pad's height in BoosterFallShare, whatever height it was dropped at.
            const double fallS = BoosterFallShare;
            double pull = 2 * (radius - plane.R0 + rising * fallS) / (fallS * fallS);
            double u = s - StageShare;
            var from = plane.At(radius + rising * u - 0.5 * pull * u * u, turn + turning * u, launch.Centre);
            double part = Math.Min(1, u / BoosterPartShare);
            var beside = CargoShuttle.Sub(pose.At, CargoShuttle.Scale(pose.Heading, BoosterDrift * u * launch.LengthM));
            from = CargoShuttle.Lerp(beside, from, part * part * part * (part * (6 * part - 15) + 10));
            var dropped = HopDirection(StageShare, gate, launch, ClimbS);
            double fallen = u / fallS;
            // It goes on turning over as its arc does, up and over and down, all of it (nose and top) about the climb plane's axis, from
            // the attitude it was let go in.
            double Lean(double v) => Math.Atan2(turning * radius, rising - pull * v) + turning * v;
            double tip = Lean(u) - Lean(0);
            var axis = Cross(plane.Out, plane.Across);
            return pose with
            {
                Booster = new FerryBooster(CargoShuttle.Add3(from, CargoShuttle.Scale(dropped, behind)), Turned(dropped, axis, tip),
                    Turned(UpFor(dropped, launch.PadNorth), axis, tip),
                    false, 1 - CargoShuttle.Smooth(u / BoosterBurnoutShare), 1 - CargoShuttle.Smooth((fallen - 0.75) / 0.25)),
            };
        }

        static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b)
            => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        // v turned by an angle about a unit axis.
        static (double X, double Y, double Z) Turned((double X, double Y, double Z) v, (double X, double Y, double Z) axis, double angle)
            => CargoShuttle.Unit(CargoShuttle.Add3(CargoShuttle.Add3(CargoShuttle.Scale(v, Math.Cos(angle)), CargoShuttle.Scale(Cross(axis, v), Math.Sin(angle))),
                CargoShuttle.Scale(axis, Dot(axis, v) * (1 - Math.Cos(angle)))), v);

        // The plane the climb is flown in, round the planet's centre: out through the pad (Out, unit, R0 metres), across from there toward
        // the gate (Across, unit), the gate's distance (R1) and how far round it is (Angle).
        readonly record struct ClimbPlane((double X, double Y, double Z) Out, (double X, double Y, double Z) Across, double R0, double R1, double Angle)
        {
            public (double X, double Y, double Z) At(double radius, double turn, (double X, double Y, double Z) centre)
                => CargoShuttle.Add3(centre, CargoShuttle.Add3(CargoShuttle.Scale(Out, radius * Math.Cos(turn)), CargoShuttle.Scale(Across, radius * Math.Sin(turn))));
        }

        static ClimbPlane PlaneOf((double X, double Y, double Z) gate, in FerryRoute route)
        {
            var from = CargoShuttle.Sub(route.Pad, route.Centre);
            var to = CargoShuttle.Sub(gate, route.Centre);
            double r0 = CargoShuttle.Length(from), r1 = CargoShuttle.Length(to);
            var a = Unit(from);
            var b = Unit(to);
            double cos = Math.Clamp(Dot(a, b), -1, 1);
            var across = CargoShuttle.Sub(b, CargoShuttle.Scale(a, cos));
            if (CargoShuttle.Length(across) < 1e-9)
                across = CargoShuttle.Sub(route.PadNorth, CargoShuttle.Scale(a, Dot(route.PadNorth, a)));
            return new ClimbPlane(a, CargoShuttle.Unit(across, Square(a)), r0, r1, Math.Acos(cos));
        }

        /// <summary>
        /// The climb's place at <paramref name="s"/> (0 on the pad, 1 at <paramref name="gate"/>) round the planet's centre
        /// (<see cref="Climb"/>).
        /// </summary>
        public static (double X, double Y, double Z) Hop(double s, (double X, double Y, double Z) gate, in FerryRoute route)
        {
            s = Math.Clamp(s, 0, 1);
            var plane = PlaneOf(gate, route);
            if (!(plane.R0 > 0) || !(plane.R1 > 0))
                return CargoShuttle.Lerp(route.Pad, gate, s);
            var (radius, turn) = Climb(s, plane, gate, route);
            return plane.At(radius, turn, route.Centre);
        }

        // How far from the planet's centre and how far round it from the pad the climb is at s. The height is a cubic from rest on the pad
        // to the gate's, rising at the end as fast as the approach starts (ApproachShare: its first metres at twice the gate's distance over
        // its time). The way round starts after VerticalShare and is done RadialShare before the end, in two parts: the kick, about as far
        // as the climb is high (so it leans over at the same pace however far the ship is), and the run, the rest, which gathers speed late.
        static (double Radius, double Turn) Climb(double s, in ClimbPlane plane, (double X, double Y, double Z) gate, in FerryRoute route)
        {
            double height = plane.R1 - plane.R0;
            double gateM = CargoShuttle.Length(CargoShuttle.Sub(gate, route.Dock));
            double m = height > 1e-6 ? Math.Clamp(2 * gateM / ApproachShare * HopShare / height, 0, 3) : 0;
            double rise = s * s * (3 - 2 * s) + m * (s * s * s - s * s);

            double vertical = VerticalShare(route);
            double w = Math.Clamp((s - vertical) / (1 - vertical - RadialShare), 0, 1);
            double kick = w * w * w * (w * (6 * w - 15) + 10);
            double run = w * w * w * w * w * w * (84 + w * (-216 + w * (189 - 56 * w)));
            double range = plane.Angle * plane.R0;
            double kickM = (0.8 + 0.7 * Heavy(route)) * Math.Max(0, height);
            double kickShare = kickM + range > 0 ? kickM / (kickM + range) : 0;
            return (plane.R0 + height * rise, plane.Angle * (kickShare * kick + (1 - kickShare) * run));
        }

        // The climb's direction of travel at s (toward the gate), from either side of it. The path itself moves meanwhile, its gate going
        // round the planet with the ship (ShipDriftShare of it): seconds is the time a whole climb takes, negative for the way down.
        static (double X, double Y, double Z) HopDirection(double s, (double X, double Y, double Z) gate, in FerryRoute route, double seconds)
        {
            const double step = 1e-4;
            var drift = CargoShuttle.Scale(route.ShipVelocityMps, step * seconds * ShipDriftShare(s));
            var ahead = Hop(Math.Min(1, s + step), CargoShuttle.Add3(gate, drift), route);
            var behind = Hop(Math.Max(0, s - step), CargoShuttle.Sub(gate, drift), route);
            return CargoShuttle.Unit(CargoShuttle.Sub(ahead, behind), Unit(CargoShuttle.Sub(Hop(s, gate, route), route.Centre)));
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
        public static Mesh3D Copy(Mesh3D model) => new((float[])model.Points.Clone(), model.Triangles, (float[])model.Normals.Clone(), model.Parts);

        static (double X, double Y, double Z) Neg((double X, double Y, double Z) v) => (-v.X, -v.Y, -v.Z);

        static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        static (double X, double Y, double Z) Unit((double X, double Y, double Z) v) => CargoShuttle.Unit(v, (0, 0, 1));

        // Some unit vector square to unit v.
        static (double X, double Y, double Z) Square((double X, double Y, double Z) v)
            => Math.Abs(v.Z) < 0.9 ? CargoShuttle.Unit((-v.Y, v.X, 0), (1, 0, 0)) : CargoShuttle.Unit((0, -v.Z, v.Y), (0, 1, 0));
    }
}
