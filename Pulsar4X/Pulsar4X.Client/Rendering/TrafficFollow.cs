using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>What a followed goods-transfer vehicle is (<see cref="TrafficFollowController"/>).</summary>
    public enum TrafficVehicleKind
    {
        /// <summary>A drop pod coming down from a ship to a colony (<see cref="DropPodDescent"/>).</summary>
        DropPod,
        /// <summary>A cargo shuttle: a ship's own from its bay (<see cref="CargoShuttle"/>), or a colony Spaceport's ferry, one vehicle
        /// from the colony's pad up to the ship and back (group -1; stitched shuttle flight 1223, <see cref="SpaceportFerryFlight"/>).</summary>
        Shuttle,
    }

    /// <summary>
    /// One vehicle of one transfer, the same from frame to frame: its kind, the ship whose transfer it flies, a group in that transfer
    /// (the drop pod stream; the shuttlebay, -1 for a Spaceport's ferries) and its number in the group. A Spaceport ferry keeps its
    /// key from liftoff on the pad to touchdown back on it, at every zoom.
    /// </summary>
    public readonly record struct TrafficVehicleKey(TrafficVehicleKind Kind, int ShipId, int Group, int Index) : IComparable<TrafficVehicleKey>
    {
        public int CompareTo(TrafficVehicleKey other)
            => (Kind, ShipId, Group, Index).CompareTo((other.Kind, other.ShipId, other.Group, other.Index));
    }

    /// <summary>
    /// A goods-transfer vehicle in flight this frame, as the map worked it out (<see cref="PlanetaryTrafficLayer.Vehicles"/>).
    /// <see cref="OffsetM"/> is where it is, for the camera to look at (<see cref="Camera.LookAt"/>): world metres, its height out of the
    /// map included, from the entity <see cref="AnchorId"/> (the planet for pods, the ship for shuttles and Spaceport ferries). <see cref="Progress"/> is the share of
    /// its trip flown (0..1); <see cref="Arrived"/> is true once it is down (touchdown) or at the far end (docked);
    /// <see cref="Shown"/> is true while it is drawn at this zoom. <see cref="PartnerId"/> (the colony or partner ship) and
    /// <see cref="PlanetId"/> (-1 for none) say which entities the transfer concerns besides the ship. <see cref="FollowZoom"/> is the
    /// zoom (pixels per AU) to watch it at; 0 keeps the zoom.
    /// </summary>
    public readonly record struct TrafficVehicle(TrafficVehicleKey Key, int AnchorId, Vector3 OffsetM, double Progress, bool Arrived,
        bool Shown, int PartnerId, int PlanetId, double FollowZoom)
    {
        /// <summary>For a Spaceport ferry near its ship, the zoom (pixels per AU) that still has the ship in view, and how far the camera
        /// is to go by it, 0..1 (<see cref="TrafficFollowController.ShipInViewZoom"/>); a share of 0 leaves the zoom alone.</summary>
        public (double Zoom, double Share) ShipInView { get; init; }

        /// <summary>True when the transfer concerns any of <paramref name="focus"/>: its ship, its colony or partner, or its planet.</summary>
        public bool Concerns(IReadOnlyCollection<int> focus)
        {
            foreach (int id in focus)
                if (id == Key.ShipId || id == PartnerId || (PlanetId >= 0 && id == PlanetId))
                    return true;
            return false;
        }
    }

    /// <summary>The map camera as the follow sees it: the point it looks at (<see cref="Camera.FocusM"/>, world metres), zoom (pixels per AU), the entity it is pinned to
    /// (null when free) and <see cref="Camera.ManualPans"/>.</summary>
    public readonly record struct FollowCamera(Vector3 WorldM, double Zoom, int? PinnedId, int ManualPans);

    /// <summary>Where the follow has the camera look this frame (<see cref="Camera.LookAt"/>): the point (world metres) and, while easing, its zoom (null: leave it).</summary>
    public readonly record struct FollowCommand(Vector3 WorldM, double? Zoom);

    /// <summary>
    /// Planetary traffic 1222, camera follow: rides the map camera on one drop pod, cargo shuttle or Spaceport ferry of the transfers
    /// the player is watching. Pure (no ImGui, no SDL, no camera), so it is tested headless; the map feeds it the live vehicles
    /// (<see cref="TrafficVehicle"/>) and the camera each frame (<see cref="Step"/>) and applies what it returns. UI thread only.
    /// <list type="bullet">
    /// <item>Offer: <see cref="Offer"/> picks what a "Follow ..." button would follow among the vehicles concerning the focus (the
    /// pinned and selected entities): drop pods before shuttles, the one with the most of its trip still to fly.</item>
    /// <item>Follow: the camera eases over <see cref="TransitionSeconds"/> to the vehicle (and to its <see cref="TrafficVehicle.FollowZoom"/>,
    /// zooming out before moving or moving before zooming in), then stays on it. Near its ship a ferry is watched from far enough out to
    /// have the ship in view as well (<see cref="TrafficVehicle.ShipInView"/>), the zoom coming back in as the two close. The player may
    /// zoom; the follow stops driving the zoom once they do.</item>
    /// <item>Next: <see cref="Next"/> moves on to the next live vehicle of the watched transfers (in key order, round).</item>
    /// <item>End of a trip: once the vehicle is down or docked, or gone, the camera stays there <see cref="LingerSeconds"/> of real
    /// time, then hands over to the vehicle closest behind on the same transfers, else goes back to where it started
    /// (<see cref="Back"/>; at the zoom the player has, if they changed it), then lets go.</item>
    /// <item>Letting go: <see cref="Release"/> (the Stop button, Escape), a pan by the player, a new pin, its anchor leaving the
    /// map, or the vehicle no longer drawn at this zoom for <see cref="UnseenSeconds"/>.</item>
    /// </list>
    /// </summary>
    public sealed class TrafficFollowController
    {
        /// <summary>How long the camera takes to ease onto a vehicle or back, seconds of real time, when the zoom changes by no more than
        /// <see cref="TransitionDecades"/> (<see cref="EaseSeconds"/>).</summary>
        public const double TransitionSeconds = 1.4;

        /// <summary>The powers of ten the zoom may change by in <see cref="TransitionSeconds"/>; more takes longer in proportion, so going
        /// from a whole planet to a ship close up is a flight in, not a snap.</summary>
        public const double TransitionDecades = 2;

        /// <summary>How long the camera's last ease takes, seconds of real time.</summary>
        public double EaseSeconds { get; private set; } = TransitionSeconds;

        /// <summary>How long the camera stays on a vehicle that is down or docked (or gone), seconds of real time.</summary>
        public const double LingerSeconds = 1.5;

        /// <summary>A followed vehicle not drawn at this zoom (the player zoomed far out or in) for this long, seconds, lets go.</summary>
        public const double UnseenSeconds = 0.75;

        /// <summary>The planet's radius on screen, pixels, at which pods are watched (<see cref="TrafficVehicle.FollowZoom"/>).</summary>
        public const double FollowBodyRadiusPx = 1600;

        /// <summary>A Spaceport ferry drawn between these lengths, pixels, is watched at the zoom the player has; outside them the
        /// camera eases to <see cref="FerryLengthPx"/> (<see cref="FerryZoom"/>).</summary>
        public const double FerryMinPx = 30, FerryMaxPx = 320;

        /// <summary>The length on screen, pixels, a ferry too small or too big to watch is brought to.</summary>
        public const double FerryLengthPx = 60;

        /// <summary>The zoom (pixels per AU) to watch a ferry <paramref name="lengthM"/> long at from a map at <paramref name="zoom"/>;
        /// 0 keeps it: the ferry already reads well. The same all the way from the pad to the ship: what changes with its height is
        /// how the ground under it is seen (<see cref="Camera.SphereOnScreen"/>).</summary>
        public static double FerryZoom(double lengthM, double zoom)
        {
            double au = Distance.MToAU(lengthM), px = au * zoom;
            if (!(au > 0) || px >= FerryMinPx && px <= FerryMaxPx)
                return 0;
            return Math.Clamp(FerryLengthPx / au, Camera.MinZoomLevel, Camera.MaxZoomLevel);
        }

        /// <summary>The least a followed ferry is drawn at while the zoom goes out to have its ship in view, pixels long: still its model
        /// (<see cref="PlanetaryTrafficLayer.FerryModelShare"/>).</summary>
        public const double FerryWithShipPx = 14;

        /// <summary>From its ship, a ferry's distance at which the zoom starts to go by the ship, and by which it does wholly, metres.</summary>
        public const double ShipFarM = 20e3, ShipNearM = 2e3;

        /// <summary>
        /// The zoom (pixels per AU) at which a ship reaching to <paramref name="distanceM"/> from the ferry the camera is on is within the window
        /// (<paramref name="viewHeightPx"/> high, the ferry in its middle), the ferry (<paramref name="lengthM"/> long) no smaller than
        /// <see cref="FerryWithShipPx"/>, and how far to go by it at that distance.
        /// </summary>
        public static (double Zoom, double Share) ShipInViewZoom(double distanceM, double lengthM, double viewHeightPx)
        {
            double share = 1 - Smooth(Math.Log(Math.Max(distanceM, 1) / ShipNearM) / Math.Log(ShipFarM / ShipNearM));
            double pxPerM = Math.Max(0.4 * viewHeightPx / Math.Max(distanceM, 1), FerryWithShipPx / lengthM);
            return (Math.Min(pxPerM / Distance.MToAU(1), Camera.MaxZoomLevel), share);
        }

        /// <summary>How fast the zoom of a ride closes on the one its ship in view asks for: the share per second of real time, and at
        /// most this many natural logs a second (about two and a half times nearer or farther), so it never jumps.</summary>
        public const double ZoomEasePerS = 2.5, MaxZoomPerS = 0.9;

        /// <summary>What the follow is doing.</summary>
        public enum FollowMode
        {
            /// <summary>Not following: the camera is the player's.</summary>
            Idle,
            /// <summary>Easing onto, or riding on, <see cref="Target"/>.</summary>
            Following,
            /// <summary><see cref="Target"/> is down, docked or gone: staying there a moment.</summary>
            Lingering,
            /// <summary>Easing back to where the follow started.</summary>
            Returning,
        }

        public FollowMode Mode { get; private set; }

        /// <summary>True while the follow drives the camera.</summary>
        public bool Active => Mode != FollowMode.Idle;

        /// <summary>The vehicle followed (or last followed while lingering); null when idle or going back.</summary>
        public TrafficVehicleKey? Target { get; private set; }

        /// <summary>
        /// True while the camera rides on (or lingers at) one of <paramref name="shipId"/>'s ship-scale shuttles, its own or a
        /// visiting Spaceport's. The ship then draws their far ends where they are, not drawn in to the screen's edge
        /// (<see cref="CargoShuttle.ScreenFrame"/>): the screen moves with the shuttle, so a clamped path would stretch as it flies.
        /// </summary>
        public bool FollowsShuttlesOf(int shipId)
            => Mode is FollowMode.Following or FollowMode.Lingering && Target is { Kind: TrafficVehicleKind.Shuttle } t && t.ShipId == shipId;

        /// <summary>The star system the follow started in.</summary>
        public string? SystemId { get; private set; }

        /// <summary>The entity the camera was pinned to when the follow started (null: free); <see cref="Back"/> returns to it.</summary>
        public int? OriginPin => _originPin;

        // Where it started: the pinned entity (null: free), the camera's point from it (from the origin when free), the zoom, and
        // the entities watched.
        int? _originPin;
        Vector3 _originOffset;
        double _originZoom;
        int[] _focus = Array.Empty<int>();

        // Where the camera is going: the anchor entity (-1: the world's origin) and the point from it.
        int _anchorId = -1;
        Vector3 _offset;

        // The ease: from a point (from the anchor) and a zoom, to the offset and _toZoom (0: zoom left alone).
        // _easeOutward: it started by zooming out.
        bool _easing, _easeOutward;
        double _easeT, _fromZoom, _toZoom;
        Vector3 _fromRel;
        // The zoom the ride is watched at away from the ship (0: the player's, left alone).
        double _homeZoom;

        double _linger, _unseen;
        int _manualPans;
        double? _lastZoom;
        bool _playerZoomed;

        /// <summary>
        /// The vehicle a "Follow ..." button offers among <paramref name="live"/> for the entities watched (<paramref name="focus"/>):
        /// of those still flying that concern them, drop pods first, then shuttles; of a kind, the one with the least of
        /// its trip flown (the longest ride). Null when there is none (the button is hidden).
        /// </summary>
        public static TrafficVehicle? Offer(IReadOnlyList<TrafficVehicle> live, IReadOnlyCollection<int> focus)
        {
            TrafficVehicle? best = null;
            foreach (var v in live)
            {
                if (v.Arrived || !v.Concerns(focus))
                    continue;
                if (best is not { } b || v.Key.Kind < b.Key.Kind || (v.Key.Kind == b.Key.Kind && v.Progress < b.Progress))
                    best = v;
            }
            return best;
        }

        /// <summary>The button's words for following a vehicle of <paramref name="kind"/>.</summary>
        public static string FollowLabel(TrafficVehicleKind kind) => "Follow " + Name(kind);

        /// <summary>A vehicle kind's name: "Drop Pod" or "Shuttle".</summary>
        public static string Name(TrafficVehicleKind kind) => kind switch
        {
            TrafficVehicleKind.DropPod => "Drop Pod",
            _ => "Shuttle",
        };

        /// <summary>
        /// Starts following <paramref name="vehicle"/> in <paramref name="systemId"/> for the entities watched
        /// (<paramref name="focus"/>), remembering the camera (<paramref name="camera"/>) to go back to. <paramref name="anchorAt"/>
        /// gives an entity's world position now (null when it is gone).
        /// </summary>
        public void Start(TrafficVehicle vehicle, IReadOnlyCollection<int> focus, string? systemId, FollowCamera camera,
            Func<int, Vector3?> anchorAt)
        {
            SystemId = systemId;
            _focus = new List<int>(focus).ToArray();
            _originPin = camera.PinnedId;
            _originOffset = camera.PinnedId is { } pin && anchorAt(pin) is { } pinAt ? camera.WorldM - pinAt : camera.WorldM;
            _originZoom = camera.Zoom;
            _manualPans = camera.ManualPans;
            _playerZoomed = false;
            _lastZoom = null;
            _homeZoom = 0;
            Begin(vehicle, camera, anchorAt);
        }

        /// <summary>Moves on to the next live vehicle of the watched transfers after the one followed (key order, round); stays when
        /// there is no other. Returns whether it moved on.</summary>
        public bool Next(IReadOnlyList<TrafficVehicle> live, FollowCamera camera, Func<int, Vector3?> anchorAt)
        {
            if (!Active)
                return false;
            TrafficVehicle? first = null, after = null;
            foreach (var v in live)
            {
                if (v.Arrived || !v.Concerns(_focus) || v.Key == Target)
                    continue;
                if (first is not { } f || v.Key.CompareTo(f.Key) < 0)
                    first = v;
                if (Target is { } t && v.Key.CompareTo(t) > 0 && (after is not { } a || v.Key.CompareTo(a.Key) < 0))
                    after = v;
            }
            if ((after ?? first) is not { } next)
                return false;
            Begin(next, camera, anchorAt);
            return true;
        }

        /// <summary>Eases the camera back to where the follow started, then lets go.</summary>
        public void Back(FollowCamera camera, Func<int, Vector3?> anchorAt) => GoBack(camera, anchorAt, _originZoom);

        void GoBack(FollowCamera camera, Func<int, Vector3?> anchorAt, double toZoom)
        {
            if (!Active)
                return;
            Mode = FollowMode.Returning;
            Target = null;
            int anchor = _originPin ?? -1;
            Vector3? at = anchor >= 0 ? anchorAt(anchor) : Vector3.Zero;
            if (at is not { } a)
            {
                Release();
                return;
            }
            _anchorId = anchor;
            _offset = _originOffset;
            // It goes from the zoom the camera has: a wheel turn just before is not the player taking the zoom from the way back.
            _lastZoom = null;
            EaseFrom(camera, a, toZoom);
        }

        /// <summary>Lets go: the camera stays where it is and is the player's again.</summary>
        public void Release()
        {
            Mode = FollowMode.Idle;
            Target = null;
            _easing = false;
        }

        /// <summary>
        /// One frame of <paramref name="dtSeconds"/> real time: reads the camera (<paramref name="camera"/>) and this frame's
        /// vehicles (<paramref name="live"/>), and returns where to put the camera (null: leave it; the follow has let go or is idle).
        /// </summary>
        public FollowCommand? Step(double dtSeconds, FollowCamera camera, IReadOnlyList<TrafficVehicle> live, Func<int, Vector3?> anchorAt)
        {
            if (!Active)
                return null;
            dtSeconds = double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0, 0.25) : 0;
            // The player panned, or pinned something else: the camera is theirs.
            if (camera.ManualPans != _manualPans || camera.PinnedId != _originPin)
            {
                Release();
                return null;
            }
            // The player zoomed (the wheel): leave the zoom to them from now on.
            if (_lastZoom is { } set && Math.Abs(camera.Zoom - set) > 1e-3 * Math.Max(1e-12, Math.Abs(set)))
            {
                _playerZoomed = true;
                _toZoom = _homeZoom = 0;
            }
            _lastZoom = null;

            if (Mode is FollowMode.Following or FollowMode.Lingering)
            {
                TrafficVehicle? found = null;
                foreach (var v in live)
                    if (v.Key == Target)
                    {
                        found = v;
                        break;
                    }
                if (found is { } f)
                {
                    // A vehicle keeps its anchor (its planet, or its ship).
                    _offset = f.OffsetM;
                    double wanted = WantedZoom(f);
                    if (wanted > 0 && _toZoom > 0)
                    {
                        // Game time may run fast: the wanted zoom can leap in a frame, the camera's never does.
                        double off = Math.Log(wanted / _toZoom);
                        double step = off * (1 - Math.Exp(-ZoomEasePerS * dtSeconds));
                        step = Math.Clamp(step, -MaxZoomPerS * dtSeconds, MaxZoomPerS * dtSeconds);
                        _toZoom = Math.Abs(off) < 1e-5 ? wanted : _toZoom * Math.Exp(step);
                    }
                    else
                        _toZoom = wanted;
                    if (Mode == FollowMode.Following && f.Arrived)
                        Linger();
                    if (Mode == FollowMode.Following && !f.Shown && !_easing)
                    {
                        _unseen += dtSeconds;
                        if (_unseen >= UnseenSeconds)
                        {
                            Release();
                            return null;
                        }
                    }
                    else
                        _unseen = 0;
                }
                else if (Mode == FollowMode.Following)
                    Linger();

                if (Mode == FollowMode.Lingering)
                {
                    _linger += dtSeconds;
                    if (_linger >= LingerSeconds)
                    {
                        if (HandOver(live) is { } next)
                            Begin(next, camera, anchorAt);
                        else
                            GoBack(camera, anchorAt, _playerZoomed ? 0 : _originZoom);
                        if (!Active)
                            return null;
                    }
                }
            }

            Vector3? anchorNow = _anchorId >= 0 ? anchorAt(_anchorId) : Vector3.Zero;
            if (anchorNow is not { } anchor)
            {
                // The anchor left the map (the ship or planet removed): back to the start if it is there (from the next frame),
                // else let go.
                if (Mode == FollowMode.Returning)
                    Release();
                else
                    GoBack(camera, anchorAt, _playerZoomed ? 0 : _originZoom);
                return null;
            }

            double sPos = 1, sZoom = 1;
            if (_easing)
            {
                _easeT += dtSeconds;
                double u = Math.Min(1, _easeT / EaseSeconds);
                if (_toZoom > 0 && _fromZoom > 0 && _toZoom != _fromZoom)
                {
                    // Zooming out: out first, then across; zooming in: across first, then in. Keeps the speed on screen down.
                    sZoom = _easeOutward ? Smooth(u / 0.7) : Smooth((u - 0.3) / 0.7);
                    sPos = _easeOutward ? Smooth((u - 0.3) / 0.7) : Smooth(u / 0.7);
                }
                else
                    sPos = Smooth(u);
                if (u >= 1)
                    _easing = false;
            }
            var world = anchor + Lerp(_fromRel, _offset, sPos);
            // Once there it is left alone while it is right (a camera keeps it as a float).
            double? zoom = null;
            if (_toZoom > 0 && _fromZoom > 0 && sZoom < 1)
                zoom = Math.Exp(Math.Log(_fromZoom) + (Math.Log(_toZoom) - Math.Log(_fromZoom)) * sZoom);
            else if (_toZoom > 0 && Math.Abs(camera.Zoom - _toZoom) > 1e-6 * _toZoom)
                zoom = _toZoom;
            _lastZoom = zoom ?? camera.Zoom;

            if (Mode == FollowMode.Returning && !_easing)
                Release();
            return new FollowCommand(world, zoom);
        }

        // Of the live vehicles of the watched transfers still flying (not the one just followed): the one closest behind on the same
        // stream, else of the same kind and ship, else of the same kind, else any; the most of its trip flown first.
        TrafficVehicle? HandOver(IReadOnlyList<TrafficVehicle> live)
        {
            TrafficVehicle? best = null;
            int bestRank = int.MaxValue;
            foreach (var v in live)
            {
                if (v.Arrived || !v.Concerns(_focus) || v.Key == Target)
                    continue;
                int rank = 3;
                if (Target is { } t && v.Key.Kind == t.Kind)
                    rank = v.Key.ShipId != t.ShipId ? 2 : v.Key.Group != t.Group ? 1 : 0;
                if (rank < bestRank || (rank == bestRank && best is { } b && v.Progress > b.Progress))
                {
                    best = v;
                    bestRank = rank;
                }
            }
            return best;
        }

        void Linger()
        {
            Mode = FollowMode.Lingering;
            _linger = 0;
        }

        void Begin(TrafficVehicle vehicle, FollowCamera camera, Func<int, Vector3?> anchorAt)
        {
            Mode = FollowMode.Following;
            Target = vehicle.Key;
            _linger = 0;
            _unseen = 0;
            Vector3? at = anchorAt(vehicle.AnchorId);
            if (at is not { } a)
            {
                Release();
                return;
            }
            _anchorId = vehicle.AnchorId;
            _offset = vehicle.OffsetM;
            if (!_playerZoomed && (vehicle.FollowZoom > 0 || _homeZoom <= 0))
                _homeZoom = vehicle.FollowZoom > 0 ? vehicle.FollowZoom : camera.Zoom;
            EaseFrom(camera, a, WantedZoom(vehicle));
        }

        // The zoom to watch the vehicle at now: the ride's, out as far as it takes to have its ship in view (0: left alone).
        double WantedZoom(TrafficVehicle vehicle)
        {
            var (inView, share) = vehicle.ShipInView;
            return share > 0 && inView < _homeZoom ? _homeZoom * Math.Pow(inView / _homeZoom, share) : _homeZoom;
        }

        // Starts an ease from the camera's point (taken from the anchor now at anchorAt) and zoom toward the offset and toZoom.
        void EaseFrom(FollowCamera camera, Vector3 anchorAt, double toZoom)
        {
            _fromRel = camera.WorldM - anchorAt;
            _fromZoom = camera.Zoom;
            _toZoom = toZoom;
            _easeOutward = toZoom < camera.Zoom;
            double decades = toZoom > 0 && camera.Zoom > 0 ? Math.Abs(Math.Log10(toZoom / camera.Zoom)) : 0;
            EaseSeconds = TransitionSeconds * Math.Max(1, decades / TransitionDecades);
            _easeT = 0;
            _easing = true;
        }

        static Vector3 Lerp(Vector3 a, Vector3 b, double t) => a + (b - a) * t;

        static double Smooth(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }
    }
}
