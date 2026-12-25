using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Shuttle job: the small cargo shuttles a ship with a shuttlebay flies while it moves cargo (<see cref="CargoShuttleView"/>),
    /// drawn with its 3D model on the map at close zoom and previewed in the designer's 3D view. Visual only.
    /// <para>
    /// How many: one per <see cref="RatePerShuttleKgS"/> of the ship's own transfer rate (rounded up), at most one per
    /// <see cref="BayM3PerShuttle"/> of its shuttlebays (and at least one), never over <see cref="MaxShuttles"/>.
    /// </para>
    /// <para>
    /// When: each shuttle flies <see cref="TripsPerShuttle"/> round trips (about <see cref="RoundTripS"/> of game time each), set by
    /// the transfer's progress (<see cref="Phase"/>): the first leaves as the transfer starts, the others one after another, and the
    /// last lands back in the bay as it ends. Between snapshots the progress runs on at the transfer rate (<see cref="ProgressNow"/>).
    /// </para>
    /// <para>
    /// Where: out of the bay through the door on the side facing the other end, out to it, a short stop there (landed out of sight
    /// at a colony), back to the door and into the bay (<see cref="Pose"/>). Outbound shuttles fly a little above the bay's middle,
    /// returning ones a little below, so they pass. Over and under 1223: a leg that would pass through the ship's own hull (the other
    /// end on the far side from the door or docking point) climbs over the hull on the way out and drops under it on the way back
    /// (<see cref="Leg"/>).
    /// </para>
    /// </summary>
    public static class CargoShuttle
    {
        /// <summary>Part of a shuttle's pale body.</summary>
        public const byte Body = 252;
        /// <summary>Part of a shuttle's cargo-yellow trim (the tail band and the engine pods).</summary>
        public const byte Trim = 251;
        /// <summary>Part of a shuttle's dark windscreen.</summary>
        public const byte Window = 250;

        /// <summary>Part of the glow behind a shuttle's engines (self-lit, see-through, pale blue).</summary>
        public const byte Glow = 249;

        /// <summary>True for a lit shuttle triangle, orbital or Spaceport (<see cref="SpaceportShuttle"/>; not its engines' <see cref="Glow"/>).</summary>
        public static bool IsShuttle(byte part) => part is Body or Trim or Window || SpaceportShuttle.IsPart(part);

        /// <summary>A shuttle part's colour before lighting, 0..1.</summary>
        public static (float R, float G, float B) Colour(byte part) => part switch
        {
            Trim => (0.95f, 0.72f, 0.18f),
            Window => (0.10f, 0.14f, 0.20f),
            _ when SpaceportShuttle.IsPart(part) => SpaceportShuttle.Colour(part),
            _ => (0.80f, 0.80f, 0.76f),
        };

        /// <summary>A ship's own transfer rate one shuttle stands for, kg/s.</summary>
        public const double RatePerShuttleKgS = 0.5;
        /// <summary>Shuttlebay volume one shuttle needs, m³.</summary>
        public const double BayM3PerShuttle = 1000;
        /// <summary>The most shuttles a ship flies at once.</summary>
        public const int MaxShuttles = 8;
        /// <summary>The round trip a shuttle aims for, seconds of game time.</summary>
        public const double RoundTripS = 3600;
        /// <summary>The most round trips one shuttle flies in a transfer (a longer transfer has longer trips).</summary>
        public const int MaxTripsPerShuttle = 100;

        /// <summary>
        /// Shuttlebay rework 1219: the most shuttles drawn from one bay (a big bay's shuttles take turns): one per door column and deck of
        /// the stock bays (6 Standard: 2 columns x 2 decks x 2 rows = 6, 4 Standard 4, 1 Light 1), at most this many.
        /// </summary>
        public const int MaxDrawnPerBay = 12;

        /// <summary>
        /// Shuttles drawn flying from <paramref name="bay"/>: its real shuttle count (<see cref="ShuttleBay.ShuttleCount"/>), at most
        /// <see cref="MaxDrawnPerBay"/>; for a bay that does not say (a colony crate, an old bay), by its rate and volume (<see cref="Count"/>).
        /// </summary>
        public static int CountFor(ShuttleBay bay, double ownRateKgS)
        {
            if (!(ownRateKgS > 0))
                return 0;
            return bay.ShuttleCount > 0 ? Math.Clamp(bay.ShuttleCount, 1, MaxDrawnPerBay) : Count(ownRateKgS, bay.VolumeM3);
        }

        /// <summary>A shuttle's length from <paramref name="bay"/>: its class's (<see cref="ShuttleBay.ShuttleLengthM"/>), else by the bay's volume.</summary>
        public static double LengthOf(ShuttleBay bay) => bay.ShuttleLengthM > 0 ? bay.ShuttleLengthM : LengthM(bay.VolumeM3);

        /// <summary>
        /// Where shuttle <paramref name="i"/> of a bay sits and which door it uses: its door column's X (the bay's door columns, in turn),
        /// its deck's middle Z (stacked from the bay's floor), and its row's side (+1 port, -1 starboard; 0: either, a one-row bay).
        /// </summary>
        public static (double X, double Z, int Side) Station(ShuttleBay bay, int i)
        {
            int columns = Math.Max(1, bay.DoorXs.Count), decks = Math.Max(1, bay.Decks);
            bool twoRows = bay.ShuttleCount >= 4;
            int perColumn = decks * (twoRows ? 2 : 1);
            int column = (i / perColumn) % columns, within = i % perColumn;
            int deck = twoRows ? within / 2 : within;
            int side = twoRows ? (within % 2 == 0 ? 1 : -1) : 0;
            double x = bay.DoorXs.Count > 0 ? bay.DoorXs[column] : bay.X;
            double deckHeight = bay.DoorHeightM > 0 ? bay.DoorHeightM : bay.HeightM / decks;
            double z = bay.Z - deckHeight * decks / 2 + (deck + 0.5) * deckHeight;
            return (x, z, side);
        }

        /// <summary>Shuttles a ship flies for its own transfer rate (kg/s) and its shuttlebays' volume (m³); 0 with no rate or no bay.</summary>
        public static int Count(double ownRateKgS, double bayVolumeM3)
        {
            if (!(ownRateKgS > 0) || !(bayVolumeM3 > 0))
                return 0;
            int byRate = (int)Math.Ceiling(ownRateKgS / RatePerShuttleKgS - 1e-9);
            int fit = Math.Max(1, (int)Math.Floor(bayVolumeM3 / BayM3PerShuttle + 1e-9));
            return Math.Clamp(Math.Min(byRate, fit), 1, MaxShuttles);
        }

        /// <summary>
        /// Round trips each shuttle flies to move <paramref name="totalKg"/> at <paramref name="rateKgS"/>: the transfer's time over
        /// <paramref name="roundTripS"/> (rounded; <see cref="RoundTripS"/> for a ship's own, <see cref="VisitorRoundTripS"/> for a
        /// Spaceport's), at least 1, at most <see cref="MaxTripsPerShuttle"/>.
        /// </summary>
        public static int TripsPerShuttle(double totalKg, double rateKgS, double roundTripS = RoundTripS)
        {
            if (!(totalKg > 0) || !(rateKgS > 0))
                return 1;
            double trips = Math.Round(totalKg / rateKgS / roundTripS);
            return (int)Math.Clamp(trips, 1, MaxTripsPerShuttle);
        }

        /// <summary>
        /// Where shuttle <paramref name="shuttle"/> (0-based) of <paramref name="count"/>, each flying <paramref name="trips"/> round
        /// trips, is at transfer <paramref name="progress"/> (0..1): the share of its current round trip flown (0..1), or null while it
        /// is in the bay (not yet out, or done). Every trip takes the same share of the transfer; shuttle i leaves i/count of a trip
        /// after the first, so the first leaves at 0 and the last is back at 1.
        /// </summary>
        public static double? Phase(double progress, int shuttle, int count, int trips)
        {
            if (count <= 0 || trips <= 0 || shuttle < 0 || shuttle >= count)
                return null;
            double trip = 1.0 / (trips + (count - 1.0) / count);
            double u = (progress - shuttle * trip / count) / trip;
            if (u < 0 || u >= trips)
                return null;
            return u - Math.Floor(u);
        }

        /// <summary>
        /// The transfer's progress now: the snapshot's <paramref name="progress"/> run on for <paramref name="elapsedS"/> seconds of
        /// game time at <paramref name="rateKgS"/> over <paramref name="totalKg"/>, never past 1. With no measured progress, null.
        /// </summary>
        public static double? ProgressNow(double? progress, double elapsedS, double rateKgS, double totalKg)
        {
            if (progress is not { } p)
                return null;
            if (elapsedS > 0 && rateKgS > 0 && totalKg > 0)
                p += elapsedS * rateKgS / totalKg;
            return Math.Clamp(p, 0, 1);
        }

        /// <summary>
        /// A transfer progress that goes round and round with <paramref name="seconds"/>, for shuttles with no transfer to follow (a
        /// top-up past its order, the designer's preview): each of <paramref name="count"/> shuttles flies one round trip of
        /// <paramref name="roundTripS"/> per lap (<see cref="Phase"/> with one trip each).
        /// </summary>
        public static double Looping(double seconds, double roundTripS, int count)
        {
            double lap = roundTripS * (1 + (Math.Max(1, count) - 1.0) / Math.Max(1, count));
            double u = seconds / lap;
            return u - Math.Floor(u);
        }

        /// <summary>A shuttle's length for a bay of <paramref name="bayVolumeM3"/>: half the bay's cube root, 4 to 16 m.</summary>
        public static double LengthM(double bayVolumeM3) => Math.Clamp(0.5 * Math.Cbrt(Math.Max(0, bayVolumeM3)), 4, 16);

        // Shares of a round trip: out through the door, out to the other end, stopped there, back to the door, into the bay.
        const double DoorOut = 0.08, Arrive = 0.42, Leave = 0.58, DoorBack = 0.92;

        /// <summary>The share of a visiting Spaceport shuttle's round trip (<see cref="VisitorPose"/>) at which it arrives at the
        /// ship: before it, it is on its way up from the planet (<see cref="SpaceportFerryFlight"/>).</summary>
        public const double VisitorArriveShare = Arrive;

        /// <summary>Stitched shuttle flight 1223: the share of a visiting Spaceport shuttle's round trip at which it leaves the ship
        /// for the planet again.</summary>
        public const double VisitorLeaveShare = Leave;

        /// <summary>
        /// A shuttle's place and heading (unit) at <paramref name="phase"/> of a round trip from the bay's middle
        /// (<paramref name="bay"/>) out through the door at (bay X, <paramref name="side"/> x door, bay Z) to
        /// <paramref name="target"/> and back, all in the ship's frame, its lane <paramref name="laneM"/> above (out) or below (back)
        /// the bay's middle once outside. <paramref name="visible"/> is false while it stops at a target it lands on
        /// (<paramref name="landsAtTarget"/>). Over and under 1223: with the ship's <paramref name="hull"/>, a leg that would pass
        /// through it goes over it on the way out and under it on the way back (<see cref="Leg"/>, sized for a shuttle
        /// <paramref name="shuttleLengthM"/> long).
        /// </summary>
        public static ((double X, double Y, double Z) At, (double X, double Y, double Z) Heading, bool Visible) Pose(double phase,
            (double X, double Y, double Z) bay, double doorY, int side, (double X, double Y, double Z) target, double laneM, bool landsAtTarget,
            HullEnvelope? hull = null, double shuttleLengthM = 0)
        {
            var inside = bay;
            var doorOut = (bay.X, side * doorY, bay.Z + laneM);
            var doorBack = (bay.X, side * doorY, bay.Z - laneM);
            var tOut = (target.X, target.Y, target.Z + laneM);
            var tBack = (target.X, target.Y, target.Z - laneM);
            var outward = Unit(Sub(doorOut, inside), (0, side, 0));
            var cruiseOut = Unit(Sub(tOut, doorOut), outward);
            var cruiseBack = Unit(Sub(doorBack, tBack), (-cruiseOut.X, -cruiseOut.Y, -cruiseOut.Z));
            var inward = (-outward.X, -outward.Y, -outward.Z);
            phase -= Math.Floor(phase);
            if (phase < DoorOut)
                return (Lerp(inside, doorOut, Smooth(phase / DoorOut)), outward, true);
            if (phase < Arrive)
            {
                double t = (phase - DoorOut) / (Arrive - DoorOut);
                var (at, tangent, routed) = Leg(doorOut, tOut, Smooth(t), hull, true, shuttleLengthM);
                var heading = Turn(outward, cruiseOut, t);
                return (at, routed ? Pitched(heading, tangent) : heading, true);
            }
            if (phase < Leave)
            {
                // Stopped at the other end: turning round, half way through it.
                double t = (phase - Arrive) / (Leave - Arrive);
                var at = Lerp(tOut, tBack, Smooth(t));
                return (at, t < 0.5 ? cruiseOut : cruiseBack, !landsAtTarget);
            }
            if (phase < DoorBack)
            {
                double t = (phase - Leave) / (DoorBack - Leave);
                var (at, tangent, routed) = Leg(tBack, doorBack, Smooth(t), hull, false, shuttleLengthM);
                var heading = Turn(cruiseBack, inward, Math.Max(0, (t - 0.85) / 0.15));
                return (at, routed ? Pitched(heading, tangent) : heading, true);
            }
            return (Lerp(doorBack, inside, Smooth((phase - DoorBack) / (1 - DoorBack))), inward, true);
        }

        /// <summary>
        /// Adds the shuttles out of their bay at transfer <paramref name="progress"/> to <paramref name="b"/>: <paramref name="count"/>
        /// of them, each flying <paramref name="trips"/> round trips, from <paramref name="bay"/> to <paramref name="target"/> (ship
        /// frame). Each goes out of the door on the target's side; with the target straight fore or aft (within the doors), they take
        /// turns, port first. With <paramref name="refuel"/>, they bring fuel to a partner ship's refuelling node: each turns belly to
        /// its hull as it stops at the hold there and runs its hose to the node (<see cref="RefuelHose.AddHeld"/>). With the ship's
        /// <paramref name="hull"/>, a shuttle whose door is on the far side from the target flies over the hull and back under it
        /// (<see cref="Pose"/>). Returns how many were added.
        /// </summary>
        public static int AddFleet(ModelMeshBuilder b, ShuttleBay bay, double progress, int count, int trips,
            (double X, double Y, double Z) target, bool landsAtTarget, RefuelHose.Hold? refuel = null, List<PlacedShuttle>? placed = null,
            HullEnvelope? hull = null)
        {
            double length = LengthOf(bay);
            int added = 0;
            for (int i = 0; i < count; i++)
            {
                if (Phase(progress, i, count, trips) is not { } phase)
                    continue;
                // Shuttlebay rework 1219: each shuttle leaves by its own door (its column, its deck; a two-row bay's row its side).
                var (sx, sz, rowSide) = Station(bay, i);
                int side = rowSide != 0 ? rowSide
                    : Math.Abs(target.Y - bay.Y) > bay.DoorY ? Math.Sign(target.Y - bay.Y) : (i % 2 == 0 ? 1 : -1);
                double laneM = bay.ShuttleCount > 0 ? 0.15 * length : 0.35 * length;
                var (at, heading, visible) = Pose(phase, (sx, bay.Y, sz), bay.DoorY + length / 2, side, target, laneM, landsAtTarget, hull, length);
                if (!visible)
                    continue;
                var model = phase >= Arrive && phase < Leave ? Stopped : Model;
                placed?.Add(new PlacedShuttle(i, at, phase));
                if (refuel is { } hold)
                {
                    var arriving = Pose(Arrive - 1e-6, (sx, bay.Y, sz), bay.DoorY + length / 2, side, target, laneM, landsAtTarget, hull, length).Heading;
                    RefuelHose.AddHeld(b, model, length, phase, Arrive, Leave, at, heading, arriving, hold);
                }
                else
                    b.AddPlaced(model, at.X, at.Y, at.Z, heading, length);
                added++;
            }
            return added;
        }

        /// <summary>A shuttle added by <see cref="AddFleet"/> or <see cref="AddVisitors"/>: its number, where (the ship's frame, metres)
        /// and its round trip's share flown (for the camera follow, <see cref="TrafficFollowController"/>).</summary>
        public readonly record struct PlacedShuttle(int Index, (double X, double Y, double Z) At, double Phase);

        /// <summary>
        /// Where a shuttle from <paramref name="bay"/> stops for a partner (<paramref name="offsetX"/>, <paramref name="offsetY"/>) away
        /// in the ship's frame (m) whose centre it keeps <paramref name="standOffM"/> from: on the line to it, that far short. A partner
        /// too near (or right on the ship) gives a spot beside the ship, four shuttle lengths out from the door on its side.
        /// Shuttle travel 1220: with the map's view (<paramref name="screen"/>), a partner off screen brings the spot in to just off the
        /// screen's edge on its side, so the shuttles are seen flying out of sight toward it and back.
        /// </summary>
        public static (double X, double Y, double Z) Target(ShuttleBay bay, double offsetX, double offsetY, double standOffM,
            ScreenFrame? screen = null)
        {
            double length = LengthOf(bay);
            double dx = offsetX - bay.X, dy = offsetY - bay.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double reach = dist - standOffM - length;
            if (reach > bay.DoorY + 4 * length)
            {
                if (screen is { } view)
                    reach = Math.Min(reach, Math.Max(bay.DoorY + 4 * length, view.ReachM((bay.X, bay.Y, bay.Z), dx / dist, dy / dist, length)));
                return (bay.X + dx / dist * reach, bay.Y + dy / dist * reach, bay.Z);
            }
            int side = dy < 0 ? -1 : 1;
            return (bay.X, bay.Y + side * (bay.DoorY + 4 * length), bay.Z);
        }

        /// <summary>
        /// Shuttlebay rework 1219: where a shuttle from <paramref name="bay"/> hovers at a partner ship to unload, in this ship's frame: the
        /// partner's docking point (<see cref="ShipMapModel.DockingPoints"/>: outside a cargo hatch for cargo, beside a fuel tank for fuel;
        /// any when it has none of that kind) nearest this ship, half a shuttle further out. The partner is at
        /// (<paramref name="offsetX"/>, <paramref name="offsetY"/>) in this ship's frame and turned <paramref name="relativeHeading"/>
        /// (radians) from it. Null when the partner has no docking point.
        /// </summary>
        public static (double X, double Y, double Z)? DockTarget(ShuttleBay bay, IReadOnlyList<DockingPoint> points, bool fuel,
            double offsetX, double offsetY, double relativeHeading)
        {
            if (points.Count == 0)
                return null;
            double c = Math.Cos(relativeHeading), s = Math.Sin(relativeHeading), half = LengthOf(bay) / 2;
            (double X, double Y, double Z)? best = null;
            double bestDistance = double.MaxValue;
            bool any = !points.Any(p => p.Fuel == fuel);
            foreach (var p in points)
            {
                if (!any && p.Fuel != fuel)
                    continue;
                double px = p.X, py = p.Y + p.Side * half;
                double x = offsetX + px * c - py * s, y = offsetY + px * s + py * c;
                double d = (x - bay.X) * (x - bay.X) + (y - bay.Y) * (y - bay.Y);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = (x, y, p.Z);
                }
            }
            return best;
        }

        /// <summary>
        /// Shuttle travel 1220: the map view a ship's shuttles are drawn in, as <see cref="ShipModelRenderer.Build"/> draws its model: the
        /// ship's middle on screen (<paramref name="CentreX"/>, <paramref name="CentreY"/>, px), its nose's turn on screen
        /// (<paramref name="Heading"/>, radians: the ship's heading plus the camera's azimuth), pixels per metre, the camera's tilt
        /// (radians), the window's size (px) and the camera's roll (radians).
        /// </summary>
        public readonly record struct ScreenFrame(double CentreX, double CentreY, double Heading, double Ppm, double Tilt,
            double WidthPx, double HeightPx, double Roll = 0)
        {
            /// <summary>
            /// How far (m) from <paramref name="from"/> (ship frame) along the ship-frame direction (<paramref name="ux"/>,
            /// <paramref name="uy"/>, unit) a shuttle <paramref name="lengthM"/> long goes before it is wholly off screen
            /// (<see cref="MetresToLeave"/>); infinite when that way does not move on screen.
            /// </summary>
            public double ReachM((double X, double Y, double Z) from, double ux, double uy, double lengthM)
            {
                double ch = Math.Cos(Heading), sh = Math.Sin(Heading), ct = Math.Cos(Tilt), st = Math.Sin(Tilt);
                double cr = Math.Cos(Roll), sr = Math.Sin(Roll);
                double x = from.X * ch - from.Y * sh, y = (from.X * sh + from.Y * ch) * ct + from.Z * st;
                double sx = CentreX + (x * cr - y * sr) * Ppm, sy = CentreY - (x * sr + y * cr) * Ppm;
                double vx = ux * ch - uy * sh, vy = (ux * sh + uy * ch) * ct;
                double dx = (vx * cr - vy * sr) * Ppm, dy = -(vx * sr + vy * cr) * Ppm;
                return MetresToLeave(sx, sy, dx, dy, WidthPx, HeightPx, lengthM * Ppm);
            }
        }

        /// <summary>
        /// Shuttle travel 1220: how far (m) from screen point (<paramref name="sx"/>, <paramref name="sy"/>) moving
        /// (<paramref name="dxPxPerM"/>, <paramref name="dyPxPerM"/>) px per metre it goes before it is <paramref name="marginPx"/> past
        /// the edge of a <paramref name="widthPx"/> x <paramref name="heightPx"/> window; 0 when it is already out that way, infinite
        /// when it does not move on screen.
        /// </summary>
        public static double MetresToLeave(double sx, double sy, double dxPxPerM, double dyPxPerM, double widthPx, double heightPx,
            double marginPx)
        {
            double tx = dxPxPerM > 1e-12 ? (widthPx + marginPx - sx) / dxPxPerM
                : dxPxPerM < -1e-12 ? (-marginPx - sx) / dxPxPerM : double.PositiveInfinity;
            double ty = dyPxPerM > 1e-12 ? (heightPx + marginPx - sy) / dyPxPerM
                : dyPxPerM < -1e-12 ? (-marginPx - sy) / dyPxPerM : double.PositiveInfinity;
            return Math.Max(0, Math.Min(tx, ty));
        }

        /// <summary>Length of a colony Spaceport's shuttle visiting a ship (m): it has no bay on the map to size it by.</summary>
        public const double VisitorLengthM = SpaceportShuttle.LengthM;

        /// <summary>
        /// Spaceport ferries 1223: a colony Spaceport's transfer rate one ferry stands for, kg/s (a ship's own shuttle stands for
        /// <see cref="RatePerShuttleKgS"/>). With <see cref="VisitorRoundTripS"/>, a ferry lifts 18 t a trip
        /// (2.5 kg/s x 7200 s); before, 0.5 kg/s x 3600 s was 1.8 t a trip, and the default 10 kg/s Spaceport flew 8 ferries of 4.5 t
        /// each an hour where it now flies 4 of 18 t every two hours. The transfer rate itself (the game's) is unchanged.
        /// </summary>
        public const double VisitorRatePerShuttleKgS = 2.5;

        /// <summary>Spaceport ferries 1223: the round trip a Spaceport ferry aims for, seconds of game time (the ground to orbit and
        /// back, longer than a ship's own shuttle's <see cref="RoundTripS"/>).</summary>
        public const double VisitorRoundTripS = 2 * RoundTripS;

        /// <summary>
        /// Shuttles a colony's Spaceport flies up to a ship for its share of a transfer (kg/s, <paramref name="partnerRateKgS"/>): by
        /// the rate, one per <see cref="VisitorRatePerShuttleKgS"/>, 1 to <see cref="MaxShuttles"/>; 0 with no rate.
        /// </summary>
        public static int VisitorCount(double partnerRateKgS)
        {
            if (!(partnerRateKgS > 0))
                return 0;
            return Math.Clamp((int)Math.Ceiling(partnerRateKgS / VisitorRatePerShuttleKgS - 1e-9), 1, MaxShuttles);
        }

        /// <summary>ADA-323: how far above (coming in) or below (going back) the docking point's level a visiting Spaceport shuttle
        /// flies, as a share of its length, so the shuttles coming up pass over the ones going down instead of through them.</summary>
        public const double VisitorLaneShare = 0.35;

        /// <summary>
        /// A visiting shuttle's place and heading (unit) at <paramref name="phase"/> of a round trip from <paramref name="far"/> (on the
        /// way to the planet) to <paramref name="dock"/> (beside the ship) and back, ship frame: in <paramref name="laneM"/> above the
        /// line, stopped at the dock while it unloads (dropping from the in lane to the out lane, level with the dock half way), out
        /// again <paramref name="laneM"/> below. Always visible (the planet end is at the planet's surface, or off screen:
        /// <see cref="AddVisitors"/>). Over and under 1223: with the ship's <paramref name="hull"/>, a dock on the far side from the
        /// planet is reached over the hull and left under it (<see cref="Leg"/>, sized for a shuttle <paramref name="shuttleLengthM"/> long).
        /// </summary>
        public static ((double X, double Y, double Z) At, (double X, double Y, double Z) Heading) VisitorPose(double phase,
            (double X, double Y, double Z) far, (double X, double Y, double Z) dock, double laneM, HullEnvelope? hull = null,
            double shuttleLengthM = 0)
        {
            var farIn = (far.X, far.Y, far.Z + laneM);
            var dockIn = (dock.X, dock.Y, dock.Z + laneM);
            var dockOut = (dock.X, dock.Y, dock.Z - laneM);
            var farOut = (far.X, far.Y, far.Z - laneM);
            var inbound = Unit(Sub(dock, far), (1, 0, 0));
            var outbound = (-inbound.X, -inbound.Y, -inbound.Z);
            phase -= Math.Floor(phase);
            if (phase < Arrive)
            {
                var (at, tangent, routed) = Leg(farIn, dockIn, Smooth(phase / Arrive), hull, true, shuttleLengthM);
                return (at, routed ? Pitched(inbound, tangent) : inbound);
            }
            if (phase < Leave)
            {
                double t = (phase - Arrive) / (Leave - Arrive);
                return (Lerp(dockIn, dockOut, Smooth(t)), Turn(inbound, outbound, Math.Max(0, (t - 0.5) / 0.5)));
            }
            var (back, backTangent, backRouted) = Leg(dockOut, farOut, Smooth((phase - Leave) / (1 - Leave)), hull, false, shuttleLengthM);
            return (back, backRouted ? Pitched(outbound, backTangent) : outbound);
        }

        /// <summary>
        /// Adds the shuttles a colony's Spaceport flies to this ship at transfer <paramref name="progress"/> to <paramref name="b"/>:
        /// <paramref name="count"/> of them, each flying <paramref name="trips"/> round trips (<see cref="Phase"/>) between the planet,
        /// (<paramref name="offsetX"/>, <paramref name="offsetY"/>) away in the ship's frame with radius <paramref name="planetRadiusM"/>,
        /// and this ship's docking points (<paramref name="points"/>: cargo hatches, or fuel tanks for <paramref name="fuel"/>; any
        /// kind when it has none of that kind), taken in turn; with no docking point, beside the hull on the planet's side,
        /// <paramref name="hullHalfWidthM"/> out. Shuttle travel 1220: with the map's view (<paramref name="screen"/>), a planet off
        /// screen brings the far end in to just off the screen's edge on the planet's side, so each shuttle is seen flying the whole
        /// way in and out (not only its last few hundred metres of a trip hundreds of km long). Fuel brought to a fuel docking
        /// point is handed over at its refuelling node: the shuttle holds belly to the hull off it and runs its hose to it
        /// (<see cref="RefuelHose.AddHeld"/>). Refuel animation 1222: with <paramref name="fuelAlongside"/> (a fuel top-off beside
        /// cargo), they take fuel tanks and cargo hatches in turn, a fuel tank first, so both are seen. Over and under 1223: with the
        /// ship's <paramref name="hull"/>, a dock on the far side from the planet is reached over the hull and left under it
        /// (<see cref="VisitorPose"/>). Returns how many were added.
        /// </summary>
        public static int AddVisitors(ModelMeshBuilder b, IReadOnlyList<DockingPoint> points, bool fuel, double progress, int count,
            int trips, double offsetX, double offsetY, double planetRadiusM, double hullHalfWidthM, ScreenFrame? screen = null,
            List<PlacedShuttle>? placed = null, bool fuelAlongside = false, HullEnvelope? hull = null)
        {
            double length = VisitorLengthM;
            var docks = new List<(double X, double Y, double Z)>();
            var holds = new List<RefuelHose.Hold?>();
            VisitorDocks(points, fuel, fuelAlongside, offsetY, hullHalfWidthM, docks, holds);
            int added = 0;
            for (int i = 0; i < count; i++)
            {
                if (Phase(progress, i, count, trips) is not { } phase)
                    continue;
                var dock = docks[i % docks.Count];
                double dx = offsetX - dock.X, dy = offsetY - dock.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double reach = dist - planetRadiusM - length;
                // The far end: on the line to the planet, short of its surface (or just off screen, nearer); with the planet too
                // near, off the docking side.
                if (dist > 0 && reach > 4 * length && screen is { } view)
                    reach = Math.Min(reach, Math.Max(4 * length, view.ReachM(dock, dx / dist, dy / dist, length)));
                var far = dist > 0 && reach >= 4 * length
                    ? (dock.X + dx / dist * reach, dock.Y + dy / dist * reach, dock.Z)
                    : (dock.X, dock.Y + (dock.Y < 0 ? -1 : 1) * 4 * length, dock.Z);
                var (at, heading) = VisitorPose(phase, far, dock, VisitorLaneShare * length, hull, length);
                placed?.Add(new PlacedShuttle(i, at, phase));
                if (holds[i % docks.Count] is { } hold)
                    RefuelHose.AddHeld(b, SpaceportShuttle.ModelFor(ShuttleVariant.Spaceport), length, phase, Arrive, Leave, at, heading, Unit(Sub(dock, far), (1, 0, 0)), hold,
                        SpaceportShuttle.BellyShare);
                else
                    b.AddPlaced(SpaceportShuttle.ModelFor(ShuttleVariant.Spaceport), at.X, at.Y, at.Z, heading, length);
                added++;
            }
            return added;
        }

        /// <summary>
        /// The places visiting Spaceport shuttles stop at a ship (<see cref="AddVisitors"/>), filled into <paramref name="docks"/>, with
        /// each one's refuelling hold (null: none) in <paramref name="holds"/>; shuttle i takes number i of them, round. Its docking
        /// points (<paramref name="points"/>) of the kind it brings (fuel tanks for <paramref name="fuel"/>, else cargo hatches; any
        /// when it has none of that kind), or, with <paramref name="fuelAlongside"/>, tanks and hatches in turn, a tank first; with no
        /// docking point, beside the hull on the planet's side (by <paramref name="planetOffsetY"/>), <paramref name="hullHalfWidthM"/> out.
        /// </summary>
        public static void VisitorDocks(IReadOnlyList<DockingPoint> points, bool fuel, bool fuelAlongside, double planetOffsetY,
            double hullHalfWidthM, List<(double X, double Y, double Z)> docks, List<RefuelHose.Hold?> holds)
        {
            double length = VisitorLengthM;
            docks.Clear();
            holds.Clear();
            void AddDock(DockingPoint p, bool refuel)
            {
                RefuelHose.Hold? hold = refuel && p.Fuel ? RefuelHose.HoldAt(p, length, bellyShare: SpaceportShuttle.BellyShare) : null;
                docks.Add(hold?.At ?? (p.X, p.Y + p.Side * length / 2, p.Z));
                holds.Add(hold);
            }
            var tanks = points.Where(p => p.Fuel).ToList();
            var hatches = points.Where(p => !p.Fuel).ToList();
            if (fuelAlongside && tanks.Count > 0 && hatches.Count > 0)
            {
                for (int k = 0; k < Math.Max(tanks.Count, hatches.Count); k++)
                {
                    if (k < tanks.Count)
                        AddDock(tanks[k], true);
                    if (k < hatches.Count)
                        AddDock(hatches[k], false);
                }
            }
            else
            {
                bool any = !points.Any(p => p.Fuel == fuel);
                foreach (var p in points)
                    if (any || p.Fuel == fuel)
                        AddDock(p, fuel);
            }
            if (docks.Count == 0)
            {
                docks.Add((0, (planetOffsetY < 0 ? -1 : 1) * (hullHalfWidthM + length), 0));
                holds.Add(null);
            }
        }

        /// <summary>Over and under 1223: how far a shuttle keeps clear of its ship's hull, in its lengths: a leg that comes this
        /// close is routed round it (<see cref="Leg"/>), and the routed leg passes at least this far above or below it.</summary>
        public const double HullClearShare = 0.25;

        /// <summary>Over and under 1223: the radius a routed leg rounds its corners with (<see cref="Leg"/>), in shuttle lengths.</summary>
        public const double CornerShare = 0.5;

        /// <summary>
        /// Over and under 1223: where a shuttle <paramref name="lengthM"/> long is at <paramref name="t"/> (0..1, already eased) of a
        /// leg from <paramref name="a"/> to <paramref name="b"/> (ship frame), and its direction of travel (unit). Straight, unless
        /// that would bring it within <see cref="HullClearShare"/> of its length of the <paramref name="hull"/>
        /// (<see cref="HullEnvelope.Crosses"/>); then (<paramref name="Routed"/>) it climbs straight up beside
        /// <paramref name="a"/> (or drops, not <paramref name="over"/>) to a level <see cref="HullClearShare"/> of its length plus a
        /// corner's radius (<see cref="CornerShare"/>) above the hull's top (below its bottom), crosses at that level and comes
        /// straight down (up) to <paramref name="b"/>, its corners rounded. Above the hull's plan it is never lower than
        /// <see cref="HullClearShare"/> of its length over the top (higher under the bottom).
        /// </summary>
        public static ((double X, double Y, double Z) At, (double X, double Y, double Z) Tangent, bool Routed) Leg(
            (double X, double Y, double Z) a, (double X, double Y, double Z) b, double t, HullEnvelope? hull, bool over, double lengthM)
        {
            double clear = HullClearShare * lengthM, radius = CornerShare * lengthM;
            if (hull == null || !(lengthM > 0) || !hull.Crosses(a, b, clear))
                return (Lerp(a, b, t), Unit(Sub(b, a), (1, 0, 0)), false);
            double level = over ? Math.Max(hull.MaxZ + clear + radius, Math.Max(a.Z, b.Z))
                : Math.Min(hull.MinZ - clear - radius, Math.Min(a.Z, b.Z));
            var (at, tangent) = Rounded(new[] { a, (a.X, a.Y, level), (b.X, b.Y, level), b }, radius, t);
            return (at, tangent, true);
        }

        // A point at t (0..1, by length) along the path through points, its corners rounded (a quadratic curve from radius before
        // each corner to radius after it, less on a short side), and its direction of travel there (unit).
        static ((double X, double Y, double Z) At, (double X, double Y, double Z) Tangent) Rounded((double X, double Y, double Z)[] points,
            double radius, double t)
        {
            // Each piece is a quadratic curve (start, control, end); a straight piece has its control half way.
            var pieces = new List<((double X, double Y, double Z) A, (double X, double Y, double Z) C, (double X, double Y, double Z) B, double Length)>();
            void Add((double X, double Y, double Z) p, (double X, double Y, double Z) c, (double X, double Y, double Z) q)
            {
                double length = (Length(Sub(c, p)) + Length(Sub(q, c)) + Length(Sub(q, p))) / 2;
                if (length > 1e-9)
                    pieces.Add((p, c, q, length));
            }
            var from = points[0];
            for (int k = 1; k < points.Length - 1; k++)
            {
                var into = Sub(points[k], points[k - 1]);
                var onward = Sub(points[k + 1], points[k]);
                double r = Math.Min(radius, Math.Min(Length(into), Length(onward)) / 2);
                var before = Sub(points[k], Scale(Unit(into, (0, 0, 0)), r));
                var after = Add3(points[k], Scale(Unit(onward, (0, 0, 0)), r));
                Add(from, Lerp(from, before, 0.5), before);
                Add(before, points[k], after);
                from = after;
            }
            Add(from, Lerp(from, points[^1], 0.5), points[^1]);
            if (pieces.Count == 0)
                return (points[0], (1, 0, 0));

            double total = 0;
            foreach (var piece in pieces)
                total += piece.Length;
            double d = Math.Clamp(t, 0, 1) * total;
            int i = 0;
            while (i < pieces.Count - 1 && d > pieces[i].Length)
                d -= pieces[i++].Length;
            var (pa, pc, pb, length) = pieces[i];
            double u = Math.Clamp(d / length, 0, 1), v = 1 - u;
            var at = Add3(Add3(Scale(pa, v * v), Scale(pc, 2 * u * v)), Scale(pb, u * u));
            var tangent = Add3(Scale(Sub(pc, pa), v), Scale(Sub(pb, pc), u));
            return (at, Unit(tangent, Unit(Sub(pb, pa), (1, 0, 0))));
        }

        // A heading tipped up or down with a routed leg's climb or drop (tangent: its direction of travel).
        static (double X, double Y, double Z) Pitched((double X, double Y, double Z) heading, (double X, double Y, double Z) tangent)
            => Unit((heading.X, heading.Y, heading.Z + 0.6 * tangent.Z), heading);

        internal static (double X, double Y, double Z) Sub((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        internal static (double X, double Y, double Z) Add3((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        internal static (double X, double Y, double Z) Scale((double X, double Y, double Z) a, double k) => (a.X * k, a.Y * k, a.Z * k);

        internal static double Length((double X, double Y, double Z) a) => Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);

        internal static (double X, double Y, double Z) Lerp((double X, double Y, double Z) a, (double X, double Y, double Z) b, double t)
            => (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        internal static double Smooth(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        internal static (double X, double Y, double Z) Unit((double X, double Y, double Z) v, (double X, double Y, double Z) fallback)
        {
            double l = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return l > 1e-9 ? (v.X / l, v.Y / l, v.Z / l) : fallback;
        }

        // From one heading to the next over the first fifth of a leg (t, 0..1 of the leg).
        static (double X, double Y, double Z) Turn((double X, double Y, double Z) from, (double X, double Y, double Z) to, double t)
        {
            // Straight between the two headings, unless they are opposite (a visitor turning round while stopped): there the
            // straight line passes through zero and the heading would flip in one step, so swing round to port instead.
            if (from.X * to.X + from.Y * to.Y + from.Z * to.Z > -0.999 || t <= 0)
                return Unit(Lerp(from, to, Smooth(t / 0.2)), to);
            double a = Math.PI * Smooth(t / 0.2), c = Math.Cos(a), s = Math.Sin(a);
            return (from.X * c - from.Y * s, from.X * s + from.Y * c, from.Z);
        }

        /// <summary>
        /// One shuttle, 1 m long, nose along +X, up +Z, middle at the origin: a chamfered body (eight sides round) that slopes down to
        /// a blunt nose with a windscreen wrapped round its top, a yellow band round the tail, two stubby engine pods beside the tail
        /// with a glow behind each. Small and fairly blocky; the chamfers and the sloped nose keep it from being a box.
        /// </summary>
        public static readonly Mesh3D Model = BuildModel(true);

        /// <summary><see cref="Model"/> with its engines off: a shuttle held at the ship or the ground it serves.</summary>
        public static readonly Mesh3D Stopped = BuildModel(false);

        static Mesh3D BuildModel(bool lit)
        {
            var b = new ModelMeshBuilder();
            // Body: x, half width, half height, middle's height, chamfer share.
            var body = new (double X, double W, double H, double Z, double C)[]
            {
                (-0.50, 0.15, 0.11, 0.00, 0.35),
                (-0.38, 0.19, 0.14, 0.00, 0.35),
                (0.14, 0.19, 0.14, 0.00, 0.35),
                (0.36, 0.16, 0.10, -0.02, 0.40),
                (0.50, 0.10, 0.06, -0.04, 0.45),
            };
            var (xs, ys, zs) = Sections(body);
            // Faces 0-2 run over the top (port chamfer, top, starboard chamfer).
            b.Loft(xs, ys, zs, (k, j) => k == 0 ? Trim : k == 2 && j <= 2 ? Window : Body, Body);
            foreach (int side in new[] { 1, -1 })
            {
                var pod = new (double X, double W, double H, double Z, double C)[]
                {
                    (-0.52, 0.045, 0.05, -0.03, 0.4),
                    (-0.20, 0.050, 0.055, -0.03, 0.4),
                    (-0.10, 0.030, 0.035, -0.03, 0.4),
                };
                var (px, py, pz) = Sections(pod, side * 0.22);
                b.Loft(px, py, pz, (k, j) => Trim, Body);
                // The engine's glow behind the pod.
                if (lit)
                    b.RevolveAlong(-0.52, side * 0.22, -0.03, -1, 0, 0, new[] { 0, 0.05, 0.12 }, new[] { 0.035, 0.03, 0 }, Glow);
            }
            return b.ToMesh();
        }

        // Eight corners round each section (a chamfered rectangle), going round from the port side's top.
        static (double[] Xs, double[][] Ys, double[][] Zs) Sections((double X, double W, double H, double Z, double C)[] sections, double y = 0)
        {
            var xs = new double[sections.Length];
            var ys = new double[sections.Length][];
            var zs = new double[sections.Length][];
            for (int k = 0; k < sections.Length; k++)
            {
                var (x, w, h, z, c) = sections[k];
                xs[k] = x;
                double wc = w * (1 - c), hc = h * (1 - c);
                ys[k] = new[] { w, wc, -wc, -w, -w, -wc, wc, w };
                zs[k] = new[] { hc, h, h, hc, -hc, -h, -h, -hc };
                for (int j = 0; j < 8; j++)
                {
                    ys[k][j] += y;
                    zs[k][j] += z;
                }
            }
            return (xs, ys, zs);
        }
    }
}
