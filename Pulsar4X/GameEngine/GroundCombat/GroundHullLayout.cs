using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Box = Pulsar4X.GroundCombat.GroundCustomHull.Box;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Arranges the parts of a custom hull. The same parts always stand in the same places:
/// <list type="number">
/// <item>The hull is a row of compartments on a floor at height 0: with the engine at the back, driver, fighting compartment, cargo and engine from
/// front to back; with it in front, engine, driver, fighting compartment and cargo. Each is as short as its parts allow.</item>
/// <item>In a turret the gun stands on the deck in the middle, with the machine gun and the crew of the mount beside it, sunk a little into the
/// hull, and the sight on top of it. The ammunition lies under them on the floor, or behind them when they stand. A driver as high as the gun is beside its barrel. In a casemate the gun is in the front of the hull with the crew at its sides.</item>
/// <item>Tracks and wheels stand in pairs along the sides, axles lie under the floor. With both, the axles are in front and the tracks behind them, as on a half-track.
/// Several sets of tracks that are in line stay beside the hull. Those that are side by side, or moved in under it, all go under its floor, the first outermost and each further one inside the one before.</item>
/// <item>An aircraft has its guns in the nose, then crew, ammunition and equipment, cargo and engine. Wings go under it with racks and stores
/// under them, rotors and beating wings on top with the stores under the belly, thrusters under both sides with the stores inside, and pods with fans beside it.</item>
/// <item>A vessel or a hovercraft has its gun on the deck in front with the ammunition under it, then the deckhouse with the crew, cargo, engine, and the drive at the stern.</item>
/// <item>The head of a harvester is not among them: it goes in front of the hull once that is wrapped round the rest (<see cref="GroundHullWrap.Head"/>).</item>
/// <item>A part that the player put somewhere stays there. One that arranged itself into its way goes to the nearest free place.</item>
/// </list>
/// Lengths are metres: to the front, to the left and up.
/// </summary>
internal sealed class GroundHullLayout
{
    const double Gap = 0.04;
    /// <summary>The least room across and up inside a ground vehicle, and inside an aircraft.</summary>
    const double WidthM = 1.6, HeightM = 1.0, FuselageM = 0.9;
    /// <summary>The least room between two tracks side by side, and between the left and the right track of a set.</summary>
    const double BetweenTracksM = 0.06, BetweenSidesM = 0.3;
    /// <summary>How high the picture of a track is at least, against its road wheels: under the hull it has room for that.</summary>
    public const double TrackOverWheel = 1.27;
    /// <summary>The least length of the room under the gun of a vessel, and how much longer than its crew a deckhouse is, with room to walk round it.</summary>
    const double DeckRoomM = 1.9, RoundTheHouseM = 1.1;
    /// <summary>A gun on a deck that is at least so wide has a turret with two of the crew in it.</summary>
    const double MannedGunM = 0.35;
    /// <summary>How deep the crew of a turret sits in the hull, at least.</summary>
    const double SunkM = 0.25;
    /// <summary>A crew that would reach further than this over the deck, on top of the ammunition, stands on the floor of the hull with the ammunition behind it.</summary>
    const double MostOverDeckM = 1;
    /// <summary>Equipment that takes more room than this goes with the cargo.</summary>
    const double LargeM3 = 0.3;
    /// <summary>A gun of a vessel that is wider than this has a turret of its own, with nobody beside it.</summary>
    const double WideGunM = 0.8;

    readonly IReadOnlyList<GroundComponentBlueprint> _parts;
    readonly GroundCustomHullSpec _spec;
    /// <summary>The parts in the turret of a vehicle; null when it has none.</summary>
    readonly HashSet<int>? _turret;
    readonly Vec3d[] _at;
    double _width, _height;

    GroundHullLayout(IReadOnlyList<GroundComponentBlueprint> parts, GroundCustomHullSpec spec, HashSet<int>? turret) => (_parts, _spec, _turret, _at) = (parts, spec, turret, new Vec3d[parts.Count]);

    double Long(int i) => _parts[i].SizeM[0];
    double Wide(int i) => _parts[i].SizeM[1];
    double High(int i) => _parts[i].SizeM[2];

    /// <summary>The top of a part under the floor: the belly plate is between, with room on both sides, and the plate's place is rounded to the millimetre.</summary>
    double UnderFloor => -(2 * _spec.ClearanceM + _spec.BellyMm / 1000 + 0.003);

    /// <summary>A long part beside the hull, such as a track, against an axle under it.</summary>
    public static bool IsAxle(GroundComponentBlueprint part) => part.Kind == GroundComponentKind.RunningGear && part.SizeM[1] > part.SizeM[0];

    public static bool IsTrack(GroundComponentBlueprint part) => part.Kind == GroundComponentKind.RunningGear && part.Wheels > 1;

    /// <summary>The head of a harvester, which digs in front of the hull and has no armour over it: which of the parts it is, or -1 for none. What flies or floats has it in the hull like any cargo, and so has a vehicle with nothing else in it; neither is a sound design.</summary>
    public static int HeadOf(IReadOnlyList<GroundComponentBlueprint> parts)
        => parts.Count < 2 || GroundFloating.HasDeck(parts) || parts.Any(p => p.Lift != GroundLiftKind.None) ? -1 : Enumerable.Range(0, parts.Count).Where(i => parts[i].HarvestKgPerDay > 0).Append(-1).First();

    /// <summary>The tracks of a vehicle by their sets, each a left and a right one.</summary>
    static List<List<int>> TrackSets(IReadOnlyList<GroundComponentBlueprint> parts)
    {
        var numbers = GroundCustomHull.Numbers(parts);
        return Enumerable.Range(0, parts.Count).Where(i => IsTrack(parts[i])).GroupBy(i => (parts[i].UniqueID, (numbers[i] + 1) / 2)).Select(g => g.ToList()).ToList();
    }

    /// <summary>Equipment that stands with the crew, and not with the cargo.</summary>
    public static bool IsSmall(GroundComponentBlueprint part) => part.Kind is not (GroundComponentKind.Cargo or GroundComponentKind.RunningGear) && !IsOfEngineRoom(part)
        && ClashRunner.SuppliesOf(part) <= 0 && part.SizeM[0] * part.SizeM[1] * part.SizeM[2] <= LargeM3;

    /// <summary>The engine, its fuel tanks and its power supply stand together.</summary>
    static bool IsOfEngineRoom(GroundComponentBlueprint part) => part.Kind is GroundComponentKind.Engine or GroundComponentKind.FuelTank or GroundComponentKind.PowerSupply;

    /// <summary>The duct round the fan of a pod, over all, and how high it is.</summary>
    public static double DuctM(GroundComponentBlueprint pod) => 2.3 * pod.BladeM;
    public static double DuctHighM(GroundComponentBlueprint pod) => 0.34 * DuctM(pod);

    /// <summary>How deep a beating wing is, from its front edge to its rear edge.</summary>
    public static double BeatingChordM(GroundComponentBlueprint wing) => 0.2 * wing.BladeM;

    /// <summary>The height of the beams on the roof that hold up two rotors or more.</summary>
    public const double BoomM = 0.2;

    /// <summary>
    /// Where the n-th of so many rotors is: one over the middle, two in front of one another, and more at the corners of a ring round the body, left and right in turn from the front
    /// and a last odd one behind. Two or more are far enough apart that their blades never meet.
    /// </summary>
    static (double X, double Y) RotorAt(int n, int count, double bladeM)
    {
        if (count == 1)
            return (0, 0);
        double apart = 2.06 * bladeM;
        if (count == 2)
            return ((n == 0 ? 0.5 : -0.5) * apart, 0);
        double ring = apart / 2 / Math.Sin(Math.PI / count), angle = n == count - 1 && count % 2 == 1 ? Math.PI : (2 * (n / 2) + 1) * Math.PI / count;
        return (ring * Math.Cos(angle), (n % 2 == 0 ? 1 : -1) * (angle == Math.PI ? 0 : ring * Math.Sin(angle)));
    }

    /// <summary>What hangs under wings: flat racks and pods, and what is fired from them.</summary>
    public static HashSet<int> Hung(IReadOnlyList<GroundComponentBlueprint> parts)
    {
        // Thrusters are in the way under the belly.
        if (parts.All(p => p.Lift is GroundLiftKind.None or GroundLiftKind.Thrusters))
            return new();
        var racks = parts.Where(p => p.Kind == GroundComponentKind.Gun && p.SizeM[2] < 0.3 * p.SizeM[1]).ToList();
        var rounds = racks.SelectMany(r => r.AlsoFires.Prepend(r.Round)).ToHashSet();
        return Enumerable.Range(0, parts.Count).Where(i => racks.Contains(parts[i]) || parts[i].Kind == GroundComponentKind.Ammunition && rounds.Contains(parts[i].Round)).ToHashSet();
    }

    /// <summary>The middle of each part, to the millimetre.</summary>
    /// <param name="turret">The parts that are on its gun mount, when that is a turret. Null: it has none, or a casemate.</param>
    /// <param name="put">Where the player put it, or null.</param>
    public static List<Vec3d> Arrange(IReadOnlyList<GroundComponentBlueprint> parts, GroundCustomHullSpec spec, HashSet<int>? turret, IReadOnlyList<Vec3d?> put)
    {
        var layout = new GroundHullLayout(parts, spec, turret);
        var tracks = new HashSet<int>();
        if (parts.Any(p => p.Lift != GroundLiftKind.None))
            layout.Aircraft();
        else if (GroundFloating.HasDeck(parts))
            layout.Vessel();
        else
        {
            layout.Vehicle();
            tracks = layout.Tracks(put);
        }
        // A sight goes with a gun that the player moved.
        if (Enumerable.Range(0, parts.Count).Where(i => parts[i].Kind == GroundComponentKind.Gun).OrderBy(i => parts[i].Secondary).Select(i => (int?)i).FirstOrDefault() is { } gun && put[gun] is { } moved)
            foreach (int i in layout.Those(GroundGunMounts.IsSight))
                layout._at[i] += moved - layout._at[gun];
        bool IsPut(int i) => put[i] != null || tracks.Contains(i);
        var at = layout._at.Select((p, i) => put[i] is { } own && !tracks.Contains(i) ? own : new Vec3d(Math.Round(p.X, 3), Math.Round(p.Y, 3), Math.Round(p.Z, 3))).ToList();
        // The player's first: the others make room for them, in their order.
        int head = HeadOf(parts);
        var settled = Enumerable.Range(0, parts.Count).Where(i => i != head && IsPut(i)).Select(i => Box.At(at[i], parts[i])).ToList();
        for (int i = 0; i < parts.Count; i++)
        {
            if (i == head || IsPut(i))
                continue;
            at[i] = NearestFree(at[i], parts[i], settled);
            settled.Add(Box.At(at[i], parts[i]));
        }
        return at;
    }

    /// <summary>The free place nearest to one, on the floor rather than above it: beside, before, behind, over or under what is in the way.</summary>
    static Vec3d NearestFree(Vec3d wanted, GroundComponentBlueprint part, List<Box> settled)
    {
        bool Free(Vec3d at) => Box.At(at, part) is var box && !settled.Any(box.Overlaps);
        if (Free(wanted))
            return wanted;
        List<double> Along(double own, double size, Func<Vec3d, double> of)
            => settled.SelectMany(b => new[] { of(b.High) + size / 2 + 0.01, of(b.Low) - size / 2 - 0.01 }).Select(v => Math.Round(v, 3)).Append(own).Distinct().ToList();
        var xs = Along(wanted.X, part.SizeM[0], v => v.X);
        var ys = Along(wanted.Y, part.SizeM[1], v => v.Y);
        var zs = Along(wanted.Z, part.SizeM[2], v => v.Z);
        double Far(Vec3d at) => Math.Abs(at.X - wanted.X) + Math.Abs(at.Y - wanted.Y) + 2 * Math.Abs(at.Z - wanted.Z);
        // Always one: beyond everything along X.
        return xs.SelectMany(x => ys.Select(y => new Vec3d(x, y, wanted.Z))).Concat(xs.SelectMany(x => zs.Select(z => new Vec3d(x, wanted.Y, z)))).Concat(ys.SelectMany(y => zs.Select(z => new Vec3d(wanted.X, y, z))))
            .OrderBy(Far).ThenBy(a => a.X).ThenBy(a => a.Y).ThenBy(a => a.Z).First(Free);
    }

    List<int> Those(Func<GroundComponentBlueprint, bool> which) => Enumerable.Range(0, _parts.Count).Where(i => which(_parts[i])).ToList();

    /// <summary>
    /// Fills a compartment, as short as it can be, by the rules of the stock hulls (<see cref="GroundPlacer"/>). Its parts get their places from its
    /// rear end at 0. The length.
    /// </summary>
    double Pack(List<int> which, double height, double least = 0)
    {
        if (which.Count == 0)
            return least;
        double width = Math.Max(_width, which.Max(Wide));
        height = Math.Max(height, which.Max(High));
        var components = which.Select(i => _parts[i]).ToList();
        for (double length = Math.Max(Math.Max(least, which.Max(Long)), which.Sum(i => Long(i) * Wide(i) * High(i)) / width / height); ; length += 0.1)
        {
            var bay = new GroundBayBlueprint { Accepts = Enum.GetValues<GroundComponentKind>().ToList(), CentreM = new[] { length / 2, 0, height / 2 }, SizeM = new[] { length, width, height } };
            List<PlacedComponent> placed;
            try
            {
                placed = GroundPlacer.Place(new GroundHullBlueprint { Bays = { bay } }, components);
            }
            catch (ArgumentException)
            {
                continue;
            }
            for (int k = 0; k < which.Count; k++)
                _at[which[k]] = placed[k].CentreM;
            return length;
        }
    }

    /// <summary>Puts compartments one behind the other, the first in front, with their middle at 0. The length of all.</summary>
    double InARow(IEnumerable<(List<int> Parts, double Length)> compartments)
    {
        var row = compartments.Where(c => c.Length > 0).ToList();
        double all = row.Sum(c => c.Length + Gap) - Gap, front = all / 2;
        foreach (var (parts, length) in row)
        {
            foreach (int i in parts)
                _at[i] += new Vec3d(front - length, 0, 0);
            front -= length + Gap;
        }
        return Math.Max(all, 0);
    }

    /// <summary>Where the n-th of so many stands along a hull, the first in front, with the outermost at its ends and never two in one place.</summary>
    static double Along(int n, int count, double part, double hull) => count == 1 ? 0 : Math.Max(hull - part, (count - 1) * (part + Gap)) * (0.5 - (double)n / (count - 1));

    void Vehicle()
    {
        var gear = Those(p => p.Kind == GroundComponentKind.RunningGear);
        var axles = gear.Where(i => IsAxle(_parts[i])).ToList();
        // Further sets of tracks find their places by the first one (Tracks).
        var sides = gear.Except(axles).Except(TrackSets(_parts).Skip(1).SelectMany(s => s)).ToList();
        var guns = Those(p => p.Kind == GroundComponentKind.Gun).OrderBy(i => _parts[i].Secondary).ToList();
        var crew = Those(p => p.Kind == GroundComponentKind.Crew);
        var engines = Those(IsOfEngineRoom);
        var ammunition = Those(p => p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0);
        // On the main gun, wherever that comes to stand.
        var sights = guns.Count > 0 ? Those(GroundGunMounts.IsSight) : new();
        var outside = gear.Append(HeadOf(_parts)).ToList();
        var rest = Enumerable.Range(0, _parts.Count).Except(outside).Except(guns).Except(crew).Except(engines).Except(ammunition).Except(sights).ToList();
        var small = rest.Where(i => IsSmall(_parts[i])).ToList();
        var cargo = rest.Except(small).ToList();
        bool front = _spec.Engine == GroundEnginePlace.Front || _spec.Engine == GroundEnginePlace.Auto && cargo.Count > 0;
        bool turret = _turret != null;

        var inside = turret || guns.Count == 0 ? Enumerable.Range(0, _parts.Count).Except(outside).Except(guns) : Enumerable.Range(0, _parts.Count).Except(outside);
        _width = inside.Select(Wide).Append(WidthM).Max();
        _height = inside.Except(crew).Except(guns).Select(High).Append(HeightM).Max();

        List<int> forward, fighting, behindThem = new();
        double fightingM;
        if (turret)
        {
            // Who is not on the mount stays in the hull.
            var up = crew.Where(_turret!.Contains).ToList();
            double floor = Math.Min(_height - SunkM, ammunition.Select(High).Append(-Gap).Max() + Gap);
            if (up.Count > 0 && floor + up.Max(High) > _height + MostOverDeckM)
                (floor, behindThem, ammunition) = (0, ammunition, new());
            var (from, to) = RoundTheGun(guns, up, _height + Gap, floor);
            fightingM = Pack(ammunition, up.Count > 0 ? floor - Gap : _height, up.Count > 0 ? to - from + 2 * Gap : 0);
            // The gun may stand out over the compartments before and behind.
            double shift = up.Count > 0 ? (fightingM - from - to) / 2 : (fightingM - Long(guns[0])) / 2;
            foreach (int i in guns.Concat(up))
                _at[i] += new Vec3d(shift, 0, 0);
            fighting = ammunition.Concat(guns).Concat(up).ToList();
            forward = crew.Except(up).Concat(small).ToList();
            // A turret with nothing under it still stands somewhere.
            fightingM = Math.Max(fightingM, 0.1);
        }
        else if (guns.Count > 0)
        {
            // Over an engine in front it needs to look over it.
            var (from, to) = RoundTheGun(guns, crew, front && engines.Count > 0 ? _height + Gap : 0.35, front && engines.Count > 0 ? 0.3 : 0);
            from = Math.Min(from, 0);
            double behind = Pack(ammunition, _height);
            foreach (int i in guns.Concat(crew))
                _at[i] += new Vec3d(behind + Gap - from, 0, 0);
            fighting = guns.Concat(crew).Concat(ammunition).ToList();
            fightingM = behind + Gap + Math.Max(to, Long(guns[0])) - from;
            forward = new();
            cargo = small.Concat(cargo).ToList();
        }
        else
            (forward, fighting, fightingM) = (crew.Concat(small).ToList(), new(), 0);

        var engineRoom = (engines, Pack(engines, _height));
        var row = new List<(List<int>, double)> { (forward, Pack(forward, _height)), (fighting, fightingM), (behindThem, Pack(behindThem, _height)), (cargo, Pack(cargo, _height)) };
        row.Insert(front ? 0 : row.Count, engineRoom);
        double length = InARow(row);
        foreach (int i in sights)
            _at[i] = _at[guns[0]] + new Vec3d((Long(i) - Long(guns[0])) / 2, 0, (High(guns[0]) + High(i)) / 2 + Gap);
        // Who reaches up to the gun is beside its barrel, not under it.
        if (turret)
            foreach (int i in forward.Where(i => _parts[i].Kind == GroundComponentKind.Crew && High(i) > _height))
                _at[i] = new Vec3d(_at[i].X, (_at[i].Y < 0 ? -1 : 1) * (_width - Wide(i)) / 2, _at[i].Z);

        for (int i = 0; i < sides.Count; i++)
            _at[sides[i]] = new Vec3d(Along(i / 2, (sides.Count + 1) / 2, sides.Max(Long), length), (i % 2 == 0 ? 1 : -1) * (_width / 2 + Gap + Wide(sides[i]) / 2), High(sides[i]) / 2);
        for (int i = 0; i < axles.Count; i++)
            _at[axles[i]] = new Vec3d(Along(i, axles.Count, axles.Max(Long), length - 0.4), 0, UnderFloor - High(axles[i]) / 2);
        if (axles.Count == 0 || sides.Count == 0 || sides.Any(i => _parts[i].Wheels < 2))
            return;
        double rear = length / 2 - 0.2;
        foreach (int i in axles)
        {
            _at[i] = new Vec3d(rear - Long(i) / 2, 0, _at[i].Z);
            rear -= Long(i) + 3 * Gap;
        }
        // To the rear end of the hull. The wheels are beside it, as the tracks are, so these never go past them.
        double ahead = sides.Max(i => _at[i].X + Long(i) / 2), reach = ahead - sides.Min(i => _at[i].X - Long(i) / 2), back = Math.Min(rear, reach - length / 2) - ahead;
        foreach (int i in sides)
            _at[i] += new Vec3d(back, 0, 0);
    }

    /// <summary>
    /// Puts the tracks of a vehicle that has several sets, or one that the player moved: both sides alike, and all on the same ground. In line with one another they stand beside the
    /// hull. When two are side by side, or one is nearer to the middle than the side of the hull, all are under the floor. Which tracks it put; none for a single set that stays where it is.
    /// </summary>
    HashSet<int> Tracks(IReadOnlyList<Vec3d?> put)
    {
        var sets = TrackSets(_parts);
        if (sets.Count == 0 || sets.Count == 1 && sets[0].All(i => put[i] == null))
            return new();
        // A hull whose parts stay where they are gets no wider by what is added to it.
        double half = (_spec.KeepPlaces ? WidthM : _width) / 2, middle = _at[sets[0][0]].X, front = middle + Long(sets[0][0]) / 2;
        bool axles = _parts.Any(IsAxle);
        var placed = sets.Select(s =>
        {
            double least = (Wide(s[0]) + BetweenSidesM) / 2;
            if (s.Where(i => put[i] != null).Select(i => put[i]).FirstOrDefault() is { } own)
                return (Put: true, own.X, Y: Math.Max(least, Math.Abs(own.Y)));
            return (Put: false, X: axles ? Math.Min(middle, front - Long(s[0]) / 2) : middle, Y: half + Gap + Wide(s[0]) / 2);
        }).ToList();
        double Inner(int n) => placed[n].Y - Wide(sets[n][0]) / 2;
        double Outer(int n) => placed[n].Y + Wide(sets[n][0]) / 2;
        bool Abreast(int a, int b) => Math.Abs(placed[a].X - placed[b].X) < (Long(sets[a][0]) + Long(sets[b][0])) / 2 - GroundCustomHull.SlackM;
        var all = Enumerable.Range(0, sets.Count).ToList();
        bool under = all.Any(n => Inner(n) < half - GroundCustomHull.SlackM || all.Any(o => o != n && Abreast(n, o)));
        if (under)
        {
            // From the side of the hull inwards, or from further out when they do not all fit.
            double side = Math.Max(half, sets.Sum(s => Wide(s[0]) + BetweenTracksM) + BetweenSidesM / 2);
            var settled = all.Where(n => placed[n].Put).ToList();
            foreach (int n in all.Where(n => !placed[n].Put))
            {
                double wide = Wide(sets[n][0]);
                var beside = settled.Where(o => Abreast(n, o)).ToList();
                double y = side - wide / 2;
                while (beside.Where(o => y - wide / 2 - BetweenTracksM < Outer(o) - 1e-6 && y + wide / 2 + BetweenTracksM > Inner(o) + 1e-6).Select(o => (int?)o).FirstOrDefault() is { } meets)
                    y = Inner(meets) - BetweenTracksM - wide / 2;
                if (y < (wide + BetweenSidesM) / 2 - 1e-6)
                    y = beside.Max(Outer) + BetweenTracksM + wide / 2;
                placed[n] = placed[n] with { Y = y };
                settled.Add(n);
            }
        }
        double ground = under ? UnderFloor - sets.Max(s => Math.Max(High(s[0]), TrackOverWheel * _parts[s[0]].WheelM)) : 0;
        foreach (int n in all)
            for (int k = 0; k < sets[n].Count; k++)
                _at[sets[n][k]] = new Vec3d(placed[n].X, (k == 0 ? 1 : -1) * placed[n].Y, ground + High(sets[n][k]) / 2);
        return sets.SelectMany(s => s).ToHashSet();
    }

    /// <summary>Whether the main gun of a vessel has a turret with two of the crew in it.</summary>
    static bool HasGunners(IReadOnlyList<GroundComponentBlueprint> parts)
        => parts.Where(p => p.Kind == GroundComponentKind.Gun).OrderBy(p => p.Secondary).FirstOrDefault()?.SizeM[1] is >= MannedGunM and <= WideGunM && parts.Count(p => p.Kind == GroundComponentKind.Crew) > 2;

    /// <summary>The least room across and up in the hull of a vessel or a hovercraft. One with a manned turret is broader, and so deeper.</summary>
    public static (double WideM, double HighM) LeastVessel(IReadOnlyList<GroundComponentBlueprint> parts)
        => !GroundFloating.IsBoat(parts) ? (2.6, HeightM) : HasGunners(parts) ? (3.1, 1.7) : (2.2, 1.1);

    void Vessel()
    {
        var least = LeastVessel(_parts);
        var drives = Those(p => p.Kind == GroundComponentKind.RunningGear);
        var guns = Those(p => p.Kind == GroundComponentKind.Gun).OrderBy(i => _parts[i].Secondary).ToList();
        var crew = Those(p => p.Kind == GroundComponentKind.Crew);
        var engines = Those(IsOfEngineRoom);
        var cargo = Those(p => p.Kind == GroundComponentKind.Cargo || p.Kind != GroundComponentKind.Ammunition && ClashRunner.SuppliesOf(p) > 0 || p.Kind == GroundComponentKind.Ammunition && p.Rounds == 0);
        var under = Enumerable.Range(0, _parts.Count).Except(drives).Except(guns).Except(crew).Except(engines).Except(cargo).ToList();
        var below = Enumerable.Range(0, _parts.Count).Except(guns).Except(crew).ToList();
        _width = below.Select(Wide).Append(least.WideM).Max();
        _height = below.Select(High).Append(least.HighM).Max();

        // Under the deck in front, and on it the guns with whoever serves them.
        var gunners = HasGunners(_parts) ? crew.Skip(1).Take(2).ToList() : new();
        double floor = Math.Max(_height - SunkM, under.Select(High).Append(0).Max() + Gap), on = 0;
        if (guns.Count > 0)
        {
            var (from, to) = RoundTheGun(guns, gunners, _height + Gap, floor);
            (from, to) = (Math.Min(from, 0), Math.Max(to, Long(guns[0])));
            // The turret is larger than what is in it.
            on = to - from + 0.8;
            foreach (int i in guns.Concat(gunners))
                _at[i] += new Vec3d(0.4 - from, 0, 0);
        }
        double forwardM = Pack(under, _height, guns.Count > 0 ? Math.Max(DeckRoomM, on) : 0);
        foreach (int i in guns.Concat(gunners))
            _at[i] += new Vec3d((forwardM - Math.Max(DeckRoomM, on)) / 2, 0, 0);

        var house = crew.Except(gunners).ToList();
        double houseM = Pack(house, 0);
        foreach (int i in house)
            _at[i] += new Vec3d(RoundTheHouseM * 0.35, 0, _height - SunkM);
        houseM += house.Count > 0 ? RoundTheHouseM : 0;
        InARow(new List<(List<int>, double)> { (under.Concat(guns).Concat(gunners).ToList(), forwardM), (house, houseM), (cargo, Pack(cargo, _height)), (engines, Pack(engines, _height)), (drives, Pack(drives, _height)) });
    }

    /// <summary>
    /// The first gun in the middle with its rear at 0, others to its right one over the other, and people at both sides: the first on the left,
    /// the next to the right behind the other guns, and so on to the back. How far the people reach along it.
    /// </summary>
    (double From, double To) RoundTheGun(List<int> guns, List<int> people, double gunFloor, double floor)
    {
        double length = Long(guns[0]), side = Wide(guns[0]) / 2 + Gap, up = gunFloor;
        _at[guns[0]] = new Vec3d(length / 2, 0, gunFloor + High(guns[0]) / 2);
        double left = 0.7 * length, right = left;
        foreach (int i in guns.Skip(1))
        {
            _at[i] = new Vec3d(length - Long(i) / 2, -side - Wide(i) / 2, up + High(i) / 2);
            up += High(i) + Gap;
            right = Math.Min(right, length - Long(i) - Gap);
        }
        // Behind the gun rather than nowhere, beside a short one.
        double from = left, to = 0;
        foreach (int i in people)
        {
            bool onLeft = left >= right;
            double x = (onLeft ? left : right) - Long(i) / 2;
            _at[i] = new Vec3d(x, (onLeft ? 1 : -1) * (side + Wide(i) / 2), floor + High(i) / 2);
            (from, to) = (Math.Min(from, x - Long(i) / 2), Math.Max(to, x + Long(i) / 2));
            if (onLeft)
                left -= Long(i) + Gap;
            else
                right -= Long(i) + Gap;
        }
        return people.Count == 0 ? (0, 0) : (from, to);
    }

    void Aircraft()
    {
        var lifts = Those(p => p.Lift != GroundLiftKind.None);
        var gear = Those(p => p.Kind == GroundComponentKind.RunningGear);
        var hung = Hung(_parts).OrderBy(i => i).ToList();
        var inside = Enumerable.Range(0, _parts.Count).Except(lifts).Except(gear).Except(hung).ToList();
        _width = inside.Select(Wide).Append(FuselageM).Max();
        _height = inside.Select(High).Append(FuselageM).Max();
        List<int> Of(Func<GroundComponentBlueprint, bool> which) => inside.Where(i => which(_parts[i])).ToList();
        var (nose, crew, engines) = (Of(p => p.Kind == GroundComponentKind.Gun), Of(p => p.Kind == GroundComponentKind.Crew), Of(IsOfEngineRoom));
        var ammunition = Of(p => p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0);
        var rest = inside.Except(nose).Except(crew).Except(engines).Except(ammunition).ToList();
        double length = InARow(new[] { nose, crew, ammunition, rest, engines }.Select(c => (c, Pack(c, _height))));

        double side = _width / 2 + _spec.ClearanceM + _spec.SidesMm / 1000, under = UnderFloor;
        // Wings side by side in pairs, one pair behind the other; a last one alone goes across.
        var wings = lifts.Where(i => _parts[i].Lift == GroundLiftKind.Wings).ToList();
        for (int i = 0; i < wings.Count; i++)
            _at[wings[i]] = new Vec3d(Along(i / 2, (wings.Count + 1) / 2, wings.Max(Long), length * 0.7), i % 2 == 0 && i == wings.Count - 1 ? 0 : (i % 2 == 0 ? 1 : -1) * Wide(wings[i]) / 2, under - High(wings[i]) / 2);
        var rotors = lifts.Where(i => _parts[i].Lift == GroundLiftKind.Rotors).ToList();
        double OnTheRoof(int i) => inside.Select(High).Append(0).Max() + 2 * _spec.ClearanceM + _spec.RoofMm / 1000 + 0.003 + High(i) / 2;
        for (int i = 0; i < rotors.Count; i++)
        {
            var (x, y) = RotorAt(i, rotors.Count, rotors.Max(r => _parts[r].BladeM));
            _at[rotors[i]] = new Vec3d(x, y, OnTheRoof(rotors[i]) + (rotors.Count > 1 ? BoomM : 0));
        }
        // Beside the body, clear of it and of one another.
        var pods = lifts.Where(i => _parts[i].Lift == GroundLiftKind.FanPods).ToList();
        for (int i = 0; i < pods.Count; i++)
            _at[pods[i]] = new Vec3d(Along(i / 2, (pods.Count + 1) / 2, pods.Max(p => DuctM(_parts[p])) + 0.1, length), (i % 2 == 0 ? 1 : -1) * (side + 0.3 + DuctM(_parts[pods[i]]) / 2), 0.62 * _height);
        // Along the back, their roots on both sides of its middle.
        var beating = lifts.Where(i => _parts[i].Lift == GroundLiftKind.FlappingWings).ToList();
        for (int i = 0; i < beating.Count; i++)
            _at[beating[i]] = new Vec3d(Along(i / 2, (beating.Count + 1) / 2, beating.Max(b => Math.Max(Long(b), 1.3 * BeatingChordM(_parts[b]))), length * 0.6), (i % 2 == 0 ? 1 : -1) * (Wide(beating[i]) / 2 + 0.1), OnTheRoof(beating[i]));
        // Apart in the middle, so that each side has a housing of its own.
        var thrusters = lifts.Except(wings).Except(rotors).Except(pods).Except(beating).ToList();
        double Outside(int i) => _spec.ClearanceM + _spec.SidesMm / 1000 + 0.05 + Wide(i) / 2;
        for (int i = 0; i < thrusters.Count; i++)
            _at[thrusters[i]] = new Vec3d(Along(i / 2, (thrusters.Count + 1) / 2, thrusters.Max(Long), length * 0.8), (i % 2 == 0 ? 1 : -1) * Outside(thrusters[i]), under - High(thrusters[i]) / 2);
        for (int i = 0; i < gear.Count; i++)
            _at[gear[i]] = new Vec3d(Along(i / 2, (gear.Count + 1) / 2, gear.Max(Long), length), IsAxle(_parts[gear[i]]) ? 0 : (i % 2 == 0 ? 1 : -1) * (side + Wide(gear[i]) / 2), under - High(gear[i]) / 2);

        if (hung.Count == 0)
            return;
        // Pylons from the body outwards as far as the wings reach, left and right in turn; a rack before its store, and a second layer under a full first.
        double top = wings.Count == 0 ? under : under - wings.Max(High) + under, first = side + 0.35, last = wings.Count == 0 ? 0 : wings.Max(i => Math.Abs(_at[i].Y) + Wide(i) / 2) - 0.3;
        int pylons = 2 * Math.Max(1, 1 + (int)((last - first) / 0.8));
        double middle = wings.Count == 0 ? 0 : _at[wings[0]].X;
        if (wings.Count == 0)
            first = Outside(hung.MaxBy(Wide));
        var racks = hung.Where(i => _parts[i].Kind == GroundComponentKind.Gun).ToList();
        var stores = hung.Except(racks).ToList();
        double rackLong = racks.Select(Long).Append(0).Max(), storeLong = stores.Select(Long).Append(0).Max(), layer = hung.Max(High) + Gap;
        foreach (var row in new[] { racks, stores })
            for (int i = 0; i < row.Count; i++)
                _at[row[i]] = new Vec3d(middle + (row == racks ? storeLong + Gap : -rackLong) / 2, (i % 2 == 0 ? 1 : -1) * (first + 0.8 * (i % pylons / 2)), top - i / pylons * layer - High(row[i]) / 2);
    }
}
