using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Fights clashes (<see cref="Run"/>): one window of a battle, a few hours in beats of some minutes, between groups on a
/// <see cref="BattleTerrain"/>. Pulsar decides who sees, moves, fires and hits; what a hit does is drawn from the duel tables.
/// <para>A runner reads the mod data once, when it first meets a design, and keeps it: make a new one when the data changes. Any thread
/// may run a clash, several at a time.</para>
/// </summary>
public sealed class ClashRunner
{
    /// <summary>Key in <see cref="GroupState.Ammo"/> of what a truck carries for others, in supply points: a point is a kilogram of ammunition, spare parts, food or water.</summary>
    public const string Supplies = "supplies";

    /// <summary>Key in <see cref="GroupState.Ammo"/> of the fuel in its vehicles, in kilograms. Without any they stand still.</summary>
    public const string Fuel = "fuel";

    /// <summary>Key in <see cref="GroupState.Ammo"/> of the fuel that it has for other groups, in kilograms.</summary>
    public const string CargoFuel = "fuel-cargo";

    /// <summary>Key in <see cref="GroupState.Ammo"/> of the food and water in ration packs and boxes, in kilograms. Only people use them up (<see cref="GroundRations"/>).</summary>
    public const string Rations = "rations";

    /// <summary>Whether a key in <see cref="GroupState.Ammo"/> is a stock in kilograms, and not a round.</summary>
    internal static bool IsStock(string key) => key is Supplies or Fuel or CargoFuel or Rations;

    /// <summary>One round as the clash needs it.</summary>
    /// <param name="Index">Its place among the rounds this runner has met.</param>
    /// <param name="Fragment">For a shell that bursts, what stands for one of its fragments.</param>
    internal sealed record Shell(int Index, GroundRoundBlueprint Round, Shell? Fragment);

    /// <summary>A gun and the rounds it can fire that its design carries.</summary>
    /// <param name="ShareWithoutLoader">Of its rate of fire (<see cref="GroundCrewWork.ShareWithoutLoader"/>).</param>
    /// <param name="SeenMm">The calibre by which its fire gives it away (<see cref="GroundFireReveal.CalibreMm"/>).</param>
    internal sealed record Weapon(GroundComponentBlueprint Gun, IReadOnlyList<Shell> Shells, double ShareWithoutLoader, double SeenMm);

    /// <summary>One ground design as the clash needs it.</summary>
    /// <param name="Index">Its place among the designs this runner has met.</param>
    /// <param name="Magazine">Rounds one of it carries when full, by round id.</param>
    /// <param name="SuppliesKg">What it carries for others.</param>
    /// <param name="TopM2">What it shows to something that comes down from above.</param>
    /// <param name="Visibility">From how far it is spotted, against a person.</param>
    /// <param name="Sight">How far it spots, against plain eyes.</param>
    /// <param name="Observer">It has the gear of a forward observer.</param>
    /// <param name="Seats">Soldiers it has room for besides its crew.</param>
    internal sealed record Piece(int Index, string Id, bool IsPerson, double TallM, double FrontM2, double SideM2, double TopM2, double Visibility, double Sight, bool Observer, double SpeedMs,
        IReadOnlyList<Weapon> Weapons, IReadOnlyDictionary<string, int> Magazine, double SuppliesKg, double FuelKg, double FuelKgPerKm, int Seats)
    {
        /// <summary>Its main gun lobs its shells.</summary>
        public bool IsArtillery { get; } = Weapons.Any(w => w.Gun.Indirect && !w.Gun.Secondary);
        /// <summary>It has a gun or missiles for aircraft.</summary>
        public bool IsAntiAir { get; } = Weapons.Any(w => w.Gun.AirRangeM > 0);
        /// <summary>How far an aircraft spots those on the ground, against plain eyes.</summary>
        public double AirSight { get; init; }
        /// <summary>The weight of vehicles and guns that it takes on its deck.</summary>
        public double DeckKg { get; init; }
        /// <summary>The food and water in its ration pack or box when full.</summary>
        public double RationsKg { get; init; }
        /// <summary>The fuel that it has for others.</summary>
        public double CargoFuelKg { get; init; }
        /// <summary>It is there to bring others supplies or fuel, also when it has a gun to defend itself (<see cref="SupportTrucks.IsSupport"/>); and as such it is armoured.</summary>
        public bool Supports { get; init; }
        public bool Armoured { get; init; }
        /// <summary>How many fuel tanks it has.</summary>
        public int Tanks { get; init; }
        /// <summary>What its crew can do at once.</summary>
        public GroundCrewWork CrewWork { get; init; }
        /// <summary>How far the gun mount of a vehicle turns, to both sides together (<see cref="Pulsar4X.Api.GroundGunMount.ArcDeg"/>). Null without one: <see cref="GroundClashRulesBlueprint.FireArcDeg"/> counts then.</summary>
        public double? MountArcDeg { get; init; }
        /// <summary>It goes under the sand (<see cref="ClashState.Hunt"/>). How wide its mouth is from the middle, and the blast under which it feels nothing.</summary>
        public bool Burrows => Mobility == GroundMobility.Burrower;
        public double EngulfM { get; init; }
        public double LeastBlastKg { get; init; }
        /// <summary>A vehicle with an engine, however slow.</summary>
        public bool Driven { get; init; }
        /// <summary>Its speed on good land when nothing but its engine holds it back, before what it is doing makes that faster (<see cref="HasteMs"/>); 0 for soldiers, vessels and what has no engine.</summary>
        public double DriveMs { get; init; }
        /// <summary>How fast it goes on good land at so many times the pace of an advance.</summary>
        public double PaceMs(double haste) => haste > 1 ? Math.Max(SpeedMs, haste * DriveMs) : SpeedMs;
        /// <summary>Its speed in a dash on good land; 0 for what does not go in dashes (<see cref="GroundDashRulesBlueprint"/>).</summary>
        public double DashMs { get; init; }
        /// <summary>What it goes on (<see cref="GroundGoing.MobilityOf"/>).</summary>
        public GroundMobility? Mobility { get; init; }
        /// <summary>How fast it goes on water, 0 for what does not; for a vessel that is its <see cref="SpeedMs"/>. And how deep it lies there.</summary>
        public double WaterSpeedMs { get; init; }
        public double DraftM { get; init; }
        /// <summary>It floats or hovers, and does not go by the ways of those on land.</summary>
        public bool OnWater => WaterSpeedMs > 0;
        /// <summary>How hard it presses on the ground (<see cref="GroundGoing.PressureOf"/>).</summary>
        public double Pressure { get; init; } = 1;
        /// <summary>The oxygen that its engines need.</summary>
        public double NeedsOxygenKPa { get; init; }
        /// <param name="oxygenKPa">Of the air there; null: enough.</param>
        public bool HasAir(double? oxygenKPa) => !(oxygenKPa < NeedsOxygenKPa);
        /// <summary>The share of ordinary smoke that it sees through, 0 to 1.</summary>
        public double SmokeSeeThrough { get; init; }
        /// <summary>How many people it can look after as a medic, and how many vehicles as a mechanic.</summary>
        public double MedicalCare { get; init; }
        public double RepairSkill { get; init; }
        /// <summary>How thick that is that it hides itself with, against what its round says.</summary>
        public double SelfSmokeShare { get; init; } = 1;
        /// <summary>The smoke it hides itself with: charges by round id. They are among its ammunition, but no gun fires them.</summary>
        public required IReadOnlyDictionary<string, int> SmokeCharges { get; init; }
    }

    /// <summary>One duel table by view (front, front hull-down, side, rear, roof) and speed band.</summary>
    /// <param name="Worth">What a hit is worth to the shooter: 1 for one that takes the target out, half for one that only hurts or damages it.</param>
    internal sealed record Duel(DuelRow[,] Rows, double[,] Worth, bool Coarse);

    readonly ModDataStore _data;
    readonly DuelTables _tables;
    readonly DuelTableSampler _sampler;
    /// <summary>By design, and for a group with techs by those too. How many designs are among them.</summary>
    readonly Dictionary<string, Piece> _pieces = new();
    int _designs;
    readonly Dictionary<string, Shell> _shells = new();
    readonly Dictionary<(string Round, string Design), Duel> _duels = new();

    readonly SortedDictionary<string, DuelTable> _used = new(StringComparer.Ordinal);

    /// <summary>The duel tables its clashes have drawn from against one of these designs, by key.</summary>
    internal List<DuelTable> TablesAgainst(IReadOnlySet<string> designs)
    {
        lock (_duels)
            return _used.Values.Where(t => designs.Contains(t.DefenderId)).ToList();
    }

    internal ModDataStore Data => _data;
    internal DuelTableSampler Sampler => _sampler;
    internal GroundCombatRulesBlueprint Rules { get; }
    internal GroundClashRulesBlueprint Clash { get; }
    internal GroundCrewRulesBlueprint Crew { get; }

    /// <summary>Goes through the groups from last to first in every step, for the test that the order cannot matter.</summary>
    internal bool Backwards { get; init; }

    public ClashRunner(ModDataStore data, DuelTables tables, DuelTableSampler sampler)
    {
        _data = data;
        _tables = tables;
        _sampler = sampler;
        Rules = data.GroundCombatRules[CoreIds.GroundCombatRules];
        Clash = Rules.Clash ?? throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' has no {nameof(GroundCombatRulesBlueprint.Clash)}, so there are no clashes");
        Crew = Rules.Battle?.Crew ?? new();
        if (Clash.DugInExposure.Count != 4 || Clash.DugInSuppression.Count != 4 || Clash.Strike.DugInExposure.Count != 4)
            throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' needs a value for each dug-in level, 0 to 3");
    }

    public ClashReport Run(ClashSetup setup) => new ClashState(this, setup).Run();

    /// <summary>
    /// Fires a hit of a clash again (<see cref="DuelTableSampler.Replay"/>). Null, with the reason, for a blast, and when the data or the
    /// engine are no longer those of the clash.
    /// </summary>
    /// <param name="tables">Those of its battle.</param>
    public DuelReplay? Replay(MemberHit hit, IEnumerable<DuelTable> tables, out string problem)
    {
        if (hit.Shot is not { } shot)
        {
            problem = _data.GroundRounds.TryGetValue(hit.RoundId, out var jaws) && jaws.Jaws ? "A sandworm swallowed or crushed it: there was no shot."
                : _data.GroundDesigns.TryGetValue(hit.DesignId, out var hurt) && hurt.Species != "" && hit.ByGroupId >= 0 && hit.RoundId == "" ? "It happened inside a transport that was knocked out: the shot was at the vehicle."
                : ClashAir.IsAir(hit.ByGroupId) ? "The burst of a bomb or rocket was not a shot at one target."
                : hit.ByGroupId < 0 ? "The blast of a strike from orbit was not a shot at one target."
                : "It was the burst of a shell, not a shot at one target, or the battle began before battles kept their shots.";
            return null;
        }
        if (_data.GroundRounds.TryGetValue(shot.RoundId, out var round) && _data.GroundDesigns.TryGetValue(hit.DesignId, out var design))
        {
            var target = GroundSceneBuilder.Build(design, _data);
            string key = _sampler.KeyOf(round, target);
            if (tables.FirstOrDefault(t => t.Key == key) is { } table)
                return _sampler.Replay(table, round, target, shot, out problem);
        }
        problem = "The game data or the damage engine have changed since this battle, so the same shot cannot be fired again.";
        return null;
    }

    /// <summary>What members carry when fresh: rounds by round id, a truck's <see cref="Supplies"/>, their <see cref="Fuel"/> and <see cref="Rations"/>, and a tanker's <see cref="CargoFuel"/>.</summary>
    public IReadOnlyDictionary<string, int> FullAmmo(IReadOnlyDictionary<string, int> members)
    {
        var ammo = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (design, count) in members)
        {
            var piece = PieceOf(design);
            foreach (var (round, rounds) in piece.Magazine.Concat(piece.SmokeCharges))
                ammo[round] = ammo.GetValueOrDefault(round) + count * rounds;
            if (piece.SuppliesKg > 0)
                ammo[Supplies] = ammo.GetValueOrDefault(Supplies) + (int)(count * piece.SuppliesKg);
            if (piece.FuelKg > 0)
                ammo[Fuel] = ammo.GetValueOrDefault(Fuel) + (int)(count * piece.FuelKg);
            if (piece.CargoFuelKg > 0)
                ammo[CargoFuel] = ammo.GetValueOrDefault(CargoFuel) + (int)(count * piece.CargoFuelKg);
            if (piece.RationsKg > 0)
                ammo[Rations] = ammo.GetValueOrDefault(Rations) + (int)(count * piece.RationsKg);
        }
        return ammo;
    }

    /// <summary>How tall a target stands, and the area it shows from the front, from abeam and from above.</summary>
    internal static (double TallM, double FrontM2, double SideM2, double TopM2) SizeOf(GroundTarget target)
    {
        var hull = target.Scene.Hull!;
        var stations = hull.Stations;
        if (hull.Faces is { } faces)
        {
            Vec3d x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
            var heights = faces.SelectMany(f => f.CornersM).Select(c => c.Z).ToList();
            return (heights.Max() - heights.Min(), GroundAim.ShownM2(faces, y, z), GroundAim.ShownM2(faces, x, z), GroundAim.ShownM2(faces, x, y));
        }
        // The outline from abeam, or of a person from the front: along the stations.
        double Along(Func<HullStation, double> half)
            => Enumerable.Range(1, stations.Count - 1).Sum(i => (stations[i].XM - stations[i - 1].XM) * (half(stations[i]) + half(stations[i - 1])));
        double across = stations.Max(s => 4 * s.HalfWidthM * s.HalfHeightM);
        return target.IsPerson ? (stations[^1].XM, Along(s => s.HalfWidthM), Along(s => s.HalfHeightM), across)
            : (2 * stations.Max(s => s.HalfHeightM), across, Along(s => s.HalfHeightM), Along(s => s.HalfWidthM));
    }

    /// <summary>From how far a unit is spotted, against a person: by its size, and by what its components say.</summary>
    /// <param name="frontM2">What it shows from the front, and from abeam (<see cref="SizeOf"/>).</param>
    internal static double VisibilityOf(double frontM2, double sideM2, IEnumerable<GroundComponentBlueprint> parts, GroundClashRulesBlueprint rules)
        => parts.Aggregate(Math.Pow((frontM2 + sideM2) / 2 / rules.SpotAreaM2, rules.SpotAreaPower), (share, part) => share * part.SpottedShare);

    /// <summary>How far a unit of these components spots, against plain eyes.</summary>
    internal static double SightOf(IEnumerable<GroundComponentBlueprint> parts) => parts.Select(p => p.SpotsShare).Append(1).Max();

    /// <summary>The share of ordinary smoke that a unit of these components sees through, 0 to 1.</summary>
    internal static double SeeThroughOf(IEnumerable<GroundComponentBlueprint> parts) => Math.Clamp(parts.Select(p => p.SmokeSeeThrough).Append(0).Max(), 0, 1);

    /// <summary>The supply points that a component holds for others.</summary>
    internal static double SuppliesOf(GroundComponentBlueprint c) => c.Kind == GroundComponentKind.Ammunition && c.Rounds == 0 ? c.MassKg : c.SupplyPoints;

    /// <summary>
    /// How fast a unit of these components goes. An engine that is too weak for the weight of its vehicle makes it slower, but never slower
    /// than its crew could push it. Several engines drive it together. A custom hull sets the limit for engines that have none.
    /// </summary>
    internal static double SpeedOf(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundClashRulesBlueprint rules)
    {
        if (person || parts.All(c => c.Kind != GroundComponentKind.Engine))
            return person ? rules.PersonSpeedMs * GroundPowerArmour.PaceOf(parts) : rules.PushedSpeedMs;
        if (GroundFloating.IsBoat(parts))
            return Math.Max(rules.PushedSpeedMs, GroundFloating.SpeedOf(parts, rules));
        return Math.Max(rules.PushedSpeedMs, FullSpeedOf(parts, rules) * Math.Min(1, HauledKg(parts) / parts.Sum(c => c.MassKg)));
    }

    /// <summary>As <see cref="Piece.DriveMs"/>.</summary>
    static double DriveMsOf(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundClashRulesBlueprint rules)
        => person || GroundFloating.IsBoat(parts) || parts.All(c => c.Kind != GroundComponentKind.Engine) ? 0 : FullSpeedOf(parts, rules) * GroundGoing.PowerShare(parts, rules.Haste.Power);

    /// <summary>As <see cref="Piece.DashMs"/>.</summary>
    internal static double DashMsOf(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundClashRulesBlueprint rules)
        => rules.Dash is not { } dash ? 0 : person ? dash.PersonMs * GroundPowerArmour.PaceOf(parts)
            : GroundFloating.IsBoat(parts) || parts.All(c => c.Kind != GroundComponentKind.Engine) ? 0 : dash.VehicleMs * FullSpeedOf(parts, rules) / rules.VehicleSpeedMs * GroundGoing.PowerShare(parts, dash.Power);

    /// <summary>How fast a group gets on in dashes when so many of its members have their turn. An engine that is too weak is no slower than its crew could push.</summary>
    /// <param name="pace">How many times the usual part of their turn they run in.</param>
    internal static double AdvanceMs(double dashMs, bool person, double share, GroundDashShareBlueprint how, GroundClashRulesBlueprint rules, double pace = 1)
        => Math.Max(person ? 0 : rules.PushedSpeedMs * Math.Min(1, pace), dashMs * share * Math.Min(1, pace * (person ? how.PersonRuns : how.VehicleRuns)));

    /// <summary>How fast a unit of these components advances on an enemy, on average.</summary>
    internal static double AdvanceMs(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundClashRulesBlueprint rules)
        => DashMsOf(parts, person, rules) is > 0 and var dash ? AdvanceMs(dash, person, rules.Dash!.Possible.Share, rules.Dash.Possible, rules) : SpeedOf(parts, person, rules);

    /// <summary>How fast a unit of these components goes at so many times the pace of an advance (<see cref="GroundHasteRulesBlueprint"/>): no faster than in one for soldiers, vessels and guns that are pushed.</summary>
    internal static double HasteMs(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, double haste, GroundClashRulesBlueprint rules)
        => haste > 1 ? Math.Max(SpeedOf(parts, person, rules), haste * DriveMsOf(parts, person, rules)) : SpeedOf(parts, person, rules);

    /// <summary>How fast a vehicle of these components goes with an engine that is strong enough.</summary>
    internal static double FullSpeedOf(IEnumerable<GroundComponentBlueprint> parts, GroundClashRulesBlueprint rules)
        => rules.VehicleSpeedMs * parts.Where(c => c.Kind == GroundComponentKind.RunningGear).Select(c => c.PaceShare).DefaultIfEmpty(1).Min() * GroundFloating.FanShare(parts);

    /// <summary>The weight that the engines of a vehicle move at full speed on what it goes on; infinite when nothing sets a limit. Less when a power supply is too small for its motors, and by the share of their power that a spice processor takes.</summary>
    internal static double HauledKg(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        var engines = parts.Where(c => c.Kind == GroundComponentKind.Engine).ToList();
        double hull = parts.Where(c => c.Kind == GroundComponentKind.Hull).Sum(c => c.HaulsKg), taken = parts.Where(c => c.ProcessKgPerDay > 0).Sum(c => c.NeedsKw);
        return engines.Any(e => e.HaulsKg <= 0) && hull <= 0 ? double.PositiveInfinity
            : (engines.Sum(e => e.HaulsKg) + hull) * GroundPropulsion.PoweredShare(parts) * parts.Where(c => c.Kind == GroundComponentKind.RunningGear).Select(c => c.PullShare).DefaultIfEmpty(1).Min()
                * (taken <= 0 ? 1 : 1 - taken / Math.Max(taken, engines.Sum(GroundCustomHull.PowerKw)));
    }

    /// <summary>A design with what a group's techs do for it (<see cref="GroupState.Techs"/>). It looks the same, and is hit the same.</summary>
    internal Piece PieceOf(string designId, IReadOnlyDictionary<string, int>? techs)
    {
        var plain = PieceOf(designId);
        if (techs == null)
            return plain;
        lock (_pieces)
        {
            string key = designId + '\n' + string.Join('\n', techs.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key} {t.Value}"));
            if (_pieces.TryGetValue(key, out var known))
                return known;
            var before = _data.GroundDesigns[designId].PartsIn(_data).ToList();
            var parts = before.Select(p => p.With(techs)).ToList();
            double drilled = SkillOf(parts) / SkillOf(before);
            // The same index, so the same duels.
            return _pieces[key] = parts.SequenceEqual(before) ? plain : plain with
            {
                Sight = SightOf(parts), AirSight = Math.Max(SightOf(parts), parts.Max(c => c.AirSpotsShare)), MedicalCare = parts.Sum(c => c.MedicalCare), RepairSkill = parts.Sum(c => c.RepairSkill), SelfSmokeShare = SmokeShareOf(parts),
                Weapons = drilled == 1 ? plain.Weapons : plain.Weapons.Select(w => w with { Gun = Fired(w.Gun, drilled) }).ToList(),
            };
        }
    }

    /// <summary>The aimed fire of a crew, against an ordinary one; 1 for a soldier.</summary>
    static double SkillOf(IEnumerable<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind == GroundComponentKind.Crew).Select(p => p.CrewSkill).DefaultIfEmpty(1).Average();

    static double SmokeShareOf(IEnumerable<GroundComponentBlueprint> parts) => parts.Where(p => p.SelfSmokeCharges > 0).Select(p => p.SelfSmokeShare).DefaultIfEmpty(1).Max();

    static GroundComponentBlueprint Fired(GroundComponentBlueprint gun, double skill)
    {
        if (skill == 1)
            return gun;
        gun = gun.Copy();
        gun.RoundsPerBeat *= skill;
        return gun;
    }

    internal Piece PieceOf(string designId)
    {
        lock (_pieces)
        {
            if (_pieces.TryGetValue(designId, out var known))
                return known;
            var design = _data.GroundDesigns[designId];
            var target = GroundSceneBuilder.Build(design, _data);
            var parts = design.PartsIn(_data).ToList();
            var guns = parts.Where(c => c.Kind == GroundComponentKind.Gun).ToList();
            var ammunition = parts.Where(c => c.Kind == GroundComponentKind.Ammunition).ToList();
            var magazine = ammunition.Where(c => c.Rounds > 0).GroupBy(c => c.Round != "" ? c.Round : guns[0].Round).ToDictionary(a => a.Key, a => a.Sum(c => c.Rounds));
            var weapons = guns.DistinctBy(g => g.UniqueID)
                .Select(g => (Gun: g, Shells: g.AlsoFires.Prepend(g.Round).Where(magazine.ContainsKey).Select(r => ShellOf(r, g.UniqueID)).ToList()))
                .Select(g => new Weapon(Fired(GroundGunMounts.Aimed(g.Gun, parts), SkillOf(parts)), g.Shells, GroundCrewWork.ShareWithoutLoader(g.Gun, Crew),
                    Clash.FireReveal is { } reveal ? GroundFireReveal.CalibreMm(g.Gun, g.Shells.Select(s => s.Round), reveal) : 0)).ToList();

            var (tall, front, side, top) = SizeOf(target);
            // On legs its hull is so much higher: it looks over more, and more of it is seen over what is before it.
            tall += parts.Max(c => c.LegM);
            // Of a vessel only what is over the water.
            double draft = GroundFloating.DraftM(parts);
            if (GroundFloating.IsBoat(parts))
                tall = Math.Max(0.5 * tall, tall - draft);
            double speed = SpeedOf(parts, target.IsPerson, Clash);
            var (own, forOthers) = GroundPropulsion.FuelOf(parts, Rules.Battle?.OwnFuelKm ?? 0);
            return _pieces[designId] = new Piece(_designs++, designId, target.IsPerson, tall, front, side, top, VisibilityOf(front, side, parts, Clash), SightOf(parts), parts.Any(c => c.Observer), speed, weapons, magazine,
                parts.Sum(SuppliesOf), own, GroundPropulsion.BurnOf(parts), parts.Sum(c => c.Seats))
            {
                DriveMs = DriveMsOf(parts, target.IsPerson, Clash), DashMs = DashMsOf(parts, target.IsPerson, Clash), CargoFuelKg = forOthers,
                Supports = SupportTrucks.IsSupport(parts, target.IsPerson, parts.Sum(SuppliesOf) + forOthers, Clash.Supply), Armoured = SupportTrucks.IsArmoured(parts, Clash.Supply), Tanks = parts.Count(c => c.Kind == GroundComponentKind.FuelTank),
                EngulfM = parts.Max(c => c.EngulfM), LeastBlastKg = parts.Max(c => c.LeastBlastKg),
                DeckKg = parts.Sum(c => c.DeckKg), RationsKg = parts.Sum(c => c.RationsKg), CrewWork = GroundCrewWork.Of(parts, target.IsPerson, Crew), MountArcDeg = design.CustomHull is { } hull && !target.IsPerson ? GroundGunMounts.Of(hull.Spec, parts, Rules.CustomHull)?.ArcDeg : null, Driven = !target.IsPerson && parts.Any(c => c.Kind == GroundComponentKind.Engine), NeedsOxygenKPa = GroundPropulsion.NeedsOxygenOf(parts), Mobility = GroundGoing.MobilityOf(parts, target.IsPerson), Pressure = target.IsPerson ? 1 : GroundGoing.PressureOf(parts, Clash),
                WaterSpeedMs = GroundFloating.IsBoat(parts) ? speed : GroundFloating.SpeedOf(parts, Clash), DraftM = draft,
                AirSight = Math.Max(SightOf(parts), parts.Max(c => c.AirSpotsShare)), SmokeSeeThrough = SeeThroughOf(parts), MedicalCare = parts.Sum(c => c.MedicalCare), RepairSkill = parts.Sum(c => c.RepairSkill), SelfSmokeShare = SmokeShareOf(parts),
                SmokeCharges = parts.Where(c => c.SelfSmokeCharges > 0).GroupBy(c => GroundSceneBuilder.Round(c.SelfSmokeRound, c.UniqueID, _data).UniqueID).ToDictionary(c => c.Key, c => c.Sum(p => p.SelfSmokeCharges)),
            };
        }
    }

    /// <summary>What a missile from orbit hits a roof with, or null when the rules name nothing.</summary>
    internal Shell? TopAttackShell()
    {
        lock (_pieces)
            return Clash.Strike.TopAttackRound == "" ? null : ShellOf(Clash.Strike.TopAttackRound, CoreIds.GroundCombatRules);
    }

    /// <summary>Called with <see cref="_pieces"/> locked.</summary>
    Shell ShellOf(string roundId, string user)
    {
        if (_shells.TryGetValue(roundId, out var known))
            return known;
        var round = GroundSceneBuilder.Round(roundId, user, _data);
        if (round.Burst != null && round.Burst.DugInShare.Count != 4)
            throw new InvalidOperationException($"the burst of '{roundId}' needs a value for each dug-in level, 0 to 3");
        var fragment = round.Burst == null ? null : ShellOf(round.Burst.Fragment, roundId);
        return _shells[roundId] = new Shell(_shells.Count, round, fragment);
    }

    internal int Shells
    {
        get
        {
            lock (_pieces)
                return _shells.Count;
        }
    }

    internal Duel DuelOf(Shell shell, Piece defender)
    {
        var key = (shell.Round.UniqueID, defender.Id);
        lock (_duels)
        {
            if (_duels.TryGetValue(key, out var known))
                return known;
            var table = _tables.Get(shell.Round, _data.GroundDesigns[defender.Id], _sampler);
            _used[table.Key] = table;
            var rows = new DuelRow[5, Rules.SpeedBands.Count];
            var worth = new double[5, Rules.SpeedBands.Count];
            foreach (var row in table.Rows)
            {
                int view = row.Aspect switch { GroundAspect.Side => 2, GroundAspect.Rear => 3, GroundAspect.Roof => 4, _ => row.Exposure == GroundExposure.Open ? 0 : 1 };
                rows[view, row.SpeedBand] = row;
                worth[view, row.SpeedBand] = (row.ShareWithAny(GroundCondition.Out)
                    + row.ShareWithAny(GroundCondition.Out | GroundCondition.CrewHurt | GroundCondition.WeaponOut | GroundCondition.MobilityOut)) / 2;
            }
            return _duels[key] = new Duel(rows, worth, table.Coarse);
        }
    }
}
