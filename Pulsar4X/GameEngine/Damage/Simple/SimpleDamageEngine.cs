using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Ships;
using System.Threading.Tasks;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.Damage;

/// <summary>Makes <see cref="SimpleDamageEngine"/>s. Always registered.</summary>
public sealed class SimpleDamageEngineFactory : IDamageEngineFactory
{
    public DamageEngineInfo Info => SimpleDamageEngine.StaticInfo;

    public IDamageEngine Create(DamageEngineContext context) => new SimpleDamageEngine(context);
}

/// <summary>
/// The "simple" damage engine: one top-down slice, armour plates that soak a share of each hit, and the rest of the
/// energy spent wrecking the components along the hit's line. Deterministic from the batch seed, whatever the thread
/// count. The formula is written out in docs/plans/damage-core-contract-notes.md.
/// <para>When the budget asks for a replay it records one <see cref="ReplayFrame"/> per hit, <see cref="ReplayStepS"/> apart:
/// the slots that hit changed, and its path as <see cref="ReplayRay"/>s in the plan (Z = 0). A kinetic or beam hit draws one
/// ray across the armour plate it crossed (the energy arriving there) and one across each component it reached while it
/// still had energy (the energy arriving at that component). A blast draws one ray from the burst to each component's
/// centre carrying that component's share. A destroyed component is also a <see cref="ReplayMoment"/>.</para>
/// </summary>
public sealed class SimpleDamageEngine : IDamageEngine
{
    public const string EngineId = "simple";
    public const string EngineVersion = "1";

    public static readonly DamageEngineInfo StaticInfo = new(
        EngineId,
        EngineVersion,
        "Simple",
        DamageCaps.Kinetic | DamageCaps.Beam | DamageCaps.Blast | DamageCaps.PriorHealth | DamageCaps.Deterministic | DamageCaps.ThreadSafe
        | DamageCaps.Replay,
        DamageCost.Instant);

    /// <summary>
    /// Energy that wrecks one kilogram of component under a beam or blast, J/kg (a tenth of what melting steel from cold takes).
    /// Kinetic hits use <see cref="DefaultKineticWreckEnergyJPerKg"/> instead.
    /// </summary>
    public const double DefaultWreckEnergyJPerKg = 1e5;

    /// <summary>
    /// Energy that wrecks one kilogram of component under a kinetic hit, J/kg. Calibrated against sandsim Pass 2's raw
    /// damaged-mass results for a 2 GJ rod (10 kg at 20 km/s) on the Expanse Flashpoint Xerxes and Medina: at the old
    /// 1e5 J/kg such a rod wrecked 6 components on the Xerxes nose and 9 on the Medina nose, while sandsim only chipped
    /// the bridge (0.917 / 0.891) behind a destroyed nose sensor on the Medina. At 1.1e7 J/kg the simple engine gives
    /// Xerxes nose bridge 0.917 and Medina nose sensor destroyed, bridge 0.944; the broadsides chip the cargo holds
    /// (Xerxes 0.910 vs sandsim 0.983, Medina 0.820 vs 0.945) instead of destroying them. One constant cannot fit all four
    /// hits exactly, because simple counts cargo, fuel and crew mass in a slot while sandsim leaves contents out of
    /// structural health. Beams and blasts keep <see cref="DefaultWreckEnergyJPerKg"/>: sandsim does not simulate them.
    /// </summary>
    public const double DefaultKineticWreckEnergyJPerKg = 1.1e7;

    /// <summary>Option key overriding both <see cref="DefaultWreckEnergyJPerKg"/> and <see cref="DefaultKineticWreckEnergyJPerKg"/>.</summary>
    public const string WreckEnergyOption = "simple.wreckEnergyJPerKg";

    /// <summary>
    /// Option key: what armour soaks of a kinetic hit, against the plain rule (1). Ground combat sets it for rounds with a hard core
    /// (<see cref="Pulsar4X.Blueprints.GroundRoundBlueprint.ArmourShare"/>); ships never do.
    /// </summary>
    public const string KineticArmourShareOption = "simple.kineticArmourShare";

    /// <summary>
    /// Option key: energy that wrecks one kilogram of a crew's slot (<see cref="BlockContents.Crew"/>), J/kg, in place of what the other
    /// slots take. Ground combat sets it, where such a slot is one person; ships never do.
    /// </summary>
    public const string CrewWreckEnergyOption = "simple.crewWreckEnergyJPerKg";

    /// <summary>A projectile of unknown material is steel.</summary>
    const double DefaultProjectileDensityKgM3 = 7850;

    /// <summary>The armour a projectile punches out is a disc this many projectile radii across (also a slow colony hit's crater, <c>ColonyImpact.CraterOf</c>).</summary>
    public const double KineticCraterRadii = 3;

    /// <summary>Smallest beam spot considered, metres (also used for a NaN spot).</summary>
    const double MinBeamRadiusM = 0.01;

    /// <summary>Armour and hull start at this temperature, K.</summary>
    const double AmbientK = 300;

    /// <summary>A contact burst still has the hull this far away, metres.</summary>
    const double MinBlastStandoffM = 0.1;

    /// <summary>
    /// Part of a contact blast's (<see cref="BlastHit.IsContact"/>) energy at the hull that enters the plate as a shock and
    /// leaves its inner face as spall, passing the armour; the rest is gas, soaked by the armour like any blast.
    /// </summary>
    public const double ContactSpallFraction = 0.2;

    /// <summary>Replay time between one hit's frame and the next. Nominal: the engine has no clock.</summary>
    public const double ReplayStepS = 0.001;

    readonly double _wreckJPerKg;
    readonly double _kineticWreckJPerKg;
    readonly double _kineticArmourShare = 1;
    readonly double? _crewWreckJPerKg;
    readonly int _threads;

    public SimpleDamageEngine(DamageEngineContext context)
    {
        _threads = Math.Max(1, context.ThreadCount);
        _wreckJPerKg = DefaultWreckEnergyJPerKg;
        _kineticWreckJPerKg = DefaultKineticWreckEnergyJPerKg;
        if (context.Options.TryGetValue(WreckEnergyOption, out var text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0)
            (_wreckJPerKg, _kineticWreckJPerKg) = (value, value);
        if (context.Options.TryGetValue(KineticArmourShareOption, out var shareText)
            && double.TryParse(shareText, NumberStyles.Float, CultureInfo.InvariantCulture, out var share) && share > 0)
            _kineticArmourShare = share;
        if (context.Options.TryGetValue(CrewWreckEnergyOption, out var crewText)
            && double.TryParse(crewText, NumberStyles.Float, CultureInfo.InvariantCulture, out var crew) && crew > 0)
            _crewWreckJPerKg = crew;
    }

    public DamageEngineInfo Info => StaticInfo;

    public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior)
        => new Scene(scene, prior);

    public ShipDamageState? CaptureState(IDamageScene scene) => null;

    public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget)
    {
        if (scene is not Scene s)
            throw new ArgumentException("The scene was not prepared by the simple engine.", nameof(scene));

        var events = batch.Events;
        var plans = new Plan[events.Count];
        if (_threads > 1 && events.Count > 1)
            Parallel.For(0, events.Count, new ParallelOptions { MaxDegreeOfParallelism = _threads }, i => plans[i] = PlanHit(s, events[i], batch.Seed, i));
        else
            for (int i = 0; i < events.Count; i++)
                plans[i] = PlanHit(s, events[i], batch.Seed, i);

        var before = new Dictionary<string, float>(s.Health);
        var armorBefore = new Dictionary<string, float>(s.ArmorHealth);
        var detail = budget.Replay?.Detail ?? ReplayDetail.None;
        var frames = new List<ReplayFrame>();
        var moments = new List<ReplayMoment>();
        for (int i = 0; i < plans.Length; i++)
        {
            if (detail == ReplayDetail.None)
            {
                Deposit(s, plans[i], null);
                continue;
            }
            var hitBefore = new Dictionary<string, float>(s.Health);
            var armorHitBefore = new Dictionary<string, float>(s.ArmorHealth);
            var rays = new List<ReplayRay>();
            Deposit(s, plans[i], rays);
            double time = i * ReplayStepS;
            var changed = new Dictionary<string, float>();
            foreach (var slot in s.Slots)
            {
                float now = s.Health[slot.Id];
                if (now == hitBefore[slot.Id])
                    continue;
                changed[slot.Id] = now;
                if (now <= 0)
                    moments.Add(new ReplayMoment(time, "destroyed", slot.Id));
            }
            foreach (var (plateId, now) in s.ArmorHealth)
                if (s.ReportsArmor(plateId) && now != armorHitBefore[plateId])
                    changed[plateId] = now;
            if (detail != ReplayDetail.Moments && (budget.Replay!.MaxFrames <= 0 || frames.Count < budget.Replay.MaxFrames))
                frames.Add(new ReplayFrame(time, changed, rays));
        }
        var replay = detail == ReplayDetail.None ? null
            : new DamageReplay(moments, Array.Empty<ReplayKeyframe>(), frames, Array.Empty<ReplayTrack>());

        var changes = new List<ComponentDamage>();
        foreach (var slot in s.Slots)
        {
            float prior = before[slot.Id];
            float now = s.Health[slot.Id];
            if (now != prior)
                changes.Add(new ComponentDamage(slot.Id, prior, now, now <= 0));
        }
        // Armour plates: only ones the prior state names, so an engine run without them (or a test's prior of components only) is unchanged. The game keeps their health.
        foreach (var plateId in s.ArmorHealth.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            float prior = armorBefore[plateId];
            float now = s.ArmorHealth[plateId];
            if (now != prior && s.ReportsArmor(plateId))
                changes.Add(new ComponentDamage(plateId, prior, now, now <= 0));
        }

        return new DamageResult(DamageStatus.Completed, EngineId, changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>(), Replay: replay);
    }

    /// <summary>What one hit does, worked out from geometry alone (so hits can be planned on several threads).</summary>
    sealed class Plan
    {
        /// <summary>Energy past the armour, J, if its plate were whole. <see cref="Deposit"/> redoes it from the plate's health then.</summary>
        public double ThroughJ;
        /// <summary>Slot id of the armour plate the hit lands on; null when it met none.</summary>
        public string? PlateId;
        /// <summary>Energy the whole plate soaks, J (thickness × footprint × strength).</summary>
        public double PlateStopJ;
        /// <summary>Area the hit removes from the plate when it is spent in full, m².</summary>
        public double FootprintM2;
        /// <summary>Area of the plate's face (its length × the slice depth), m².</summary>
        public double PlateFaceM2;
        /// <summary>Slots in the order the hit reaches them (kinetic and beam).</summary>
        public List<Slot> Path = new();
        /// <summary>Share of the through energy per slot (blast); null for a path hit.</summary>
        public Dictionary<Slot, double>? Shares;
        /// <summary>True for a kinetic hit, which wrecks at the kinetic wreck energy.</summary>
        public bool Kinetic;

        // For replay rays only.
        /// <summary>Energy arriving at the armour, J (after reflection for a beam, the share reaching the hull for a blast).</summary>
        public double IncomingJ;
        /// <summary>Where the hit crosses the armour plate; null when it met none.</summary>
        public (Vec2d From, Vec2d To)? ArmorSpan;
        /// <summary>Where a path hit crosses each slot on its path.</summary>
        public Dictionary<Slot, (Vec2d From, Vec2d To)> Spans = new();
        /// <summary>The burst point of a blast.</summary>
        public Vec2d Burst;

        /// <summary>A contact blast's spall, J: spread over the slots like the rest of the blast, but past the armour.</summary>
        public double SpallJ;

        /// <summary>The filler a kinetic hit carries (<see cref="KineticHit.InternalBurst"/>); null for none.</summary>
        public InternalBurstSpec? InternalBurst;
        /// <summary>The filler going off on the hull, for a penetrator the armour stops.</summary>
        public Plan? OutsideBurst;
        /// <summary>Scatter of each slot's share of an internal burst.</summary>
        public Dictionary<Slot, double>? BurstScatter;
        /// <summary>The hit's line: origin, unit direction, and the distance along it where it meets the ship.</summary>
        public Vec2d Origin, Dir;
        public double EntryT;
        /// <summary>How far the penetrator travels in its fuze delay, m.</summary>
        public double FuzeTravelM;
    }

    Plan PlanHit(Scene s, DamageEvent hit, ulong seed, int index)
    {
        var plan = new Plan();
        if (s.Slots.Count == 0 && s.Armor.Count == 0)
            return plan;

        var rng = new Pcg32Random(SeedTree.Mix(seed ^ SeedTree.Mix((ulong)index + 1)));
        var dir = new Vec2d(hit.Impact.Direction.X, hit.Impact.Direction.Y);
        if (dir.Length <= 0)
            dir = new Vec2d(-1, 0);
        dir = dir * (1 / dir.Length);
        var origin = new Vec2d(hit.Impact.EntryM.X, hit.Impact.EntryM.Y);

        if (hit is InsideDetonation charge)
        {
            // It lies inside: no armour in its way and no line to follow. A shaped charge counts as a plain one.
            plan.InternalBurst = new InternalBurstSpec(charge.YieldJ, 0);
            plan.ThroughJ = charge.YieldJ;
            (plan.Origin, plan.Dir) = (origin, dir);
            plan.BurstScatter = new Dictionary<Slot, double>();
            foreach (var slot in s.Slots)
                plan.BurstScatter[slot] = 0.5 + rng.NextDouble();
            return plan;
        }

        // A line that misses the whole ship is re-aimed at its centre: the weapon already rolled to hit.
        if (!s.AllBounds().Any(b => RayEnters(b, origin, dir, out _)))
            origin = dir * -(s.Slice.WidthM + s.Slice.HeightM);

        SceneBlock? plate = null;
        double plateT = double.MaxValue, plateExitT = 0;
        foreach (var armor in s.Armor)
            if (RaySpan(armor.BoundsM, origin, dir, out double t, out double exit) && t < plateT)
                (plate, plateT, plateExitT) = (armor, t, exit);
        if (plate != null)
            plan.ArmorSpan = (origin + dir * plateT, origin + dir * plateExitT);

        double incoming;
        double footprintM2;
        double strengthJm3; // energy the armour soaks per m³ it loses
        // A hit from straight above or below meets the ship's top or bottom armour (item 75), which is no part of the plan: its own
        // thickness, and the wear on the upright plate the line crosses, as the plan is all this engine has.
        var flat = ArmorFaces.IsTopOrBottom(hit.Impact.Direction) ? hit.Impact.Direction.Z < 0 ? s.Dorsal : s.Ventral : null;
        string? armorKey = flat?.MaterialKey ?? plate?.MaterialKey;
        MaterialProfile? armorMat = armorKey != null ? s.Materials[armorKey] : null;

        switch (hit)
        {
            case KineticHit k:
                plan.Kinetic = true;
                incoming = k.IncomingEnergyJ;
                double rho = k.ProjectileMaterialKey != null && s.Materials.TryGetValue(k.ProjectileMaterialKey, out var pm) ? pm.DensityKgM3 : DefaultProjectileDensityKgM3;
                double rp = k.ProjectileRadiusM > 0 ? k.ProjectileRadiusM : Math.Cbrt(3 * Math.Max(k.MassKg, 0) / (4 * Math.PI * rho));
                footprintM2 = Math.PI * Math.Pow(KineticCraterRadii * rp, 2);
                strengthJm3 = _kineticArmourShare * (armorMat?.TensileStrengthPa ?? 0);
                break;
            case BeamHit b:
                // The armour reflects its share at this wavelength; the rest is absorbed over the spot. Fluence
                // F = incoming / footprint (J/m²) melts through U = ρ c_p (T_melt − T_ambient) J/m³, so the plate stops
                // thickness × footprint × U and a wider spot (longer range, worse optics) spends more on the armour.
                double reflected = armorMat != null ? b.EnergyJ * armorMat.ReflectivityAt(b.WavelengthNm) : 0;
                incoming = Math.Max(0, b.EnergyJ - reflected);
                double spotM = double.IsNaN(b.BeamRadiusM) ? MinBeamRadiusM : Math.Max(b.BeamRadiusM, MinBeamRadiusM);
                footprintM2 = Math.PI * Math.Pow(spotM, 2);
                strengthJm3 = armorMat == null ? 0 : armorMat.DensityKgM3 * armorMat.HeatCapacityJKgK * Math.Max(0, armorMat.MeltingPointK - AmbientK);
                break;
            case BlastHit x:
                double r = Math.Max(x.StandoffM, MinBlastStandoffM);
                double presentedM2 = (Math.Abs(dir.Y) * s.Slice.WidthM + Math.Abs(dir.X) * s.Slice.HeightM) * s.Slice.DepthM;
                incoming = Math.Max(0, x.YieldJ) * Math.Min(0.5, presentedM2 / (4 * Math.PI * r * r));
                footprintM2 = presentedM2;
                strengthJm3 = armorMat?.TensileStrengthPa ?? 0;
                break;
            default:
                return plan; // not a hit this engine knows
        }

        if (hit is BlastHit { IsContact: true })
        {
            plan.SpallJ = incoming * ContactSpallFraction;
            incoming -= plan.SpallJ;
        }

        double thickness = flat != null ? flat.ThicknessM : plate == null ? 0 : plate.ThicknessM > 0 ? plate.ThicknessM : Math.Min(plate.BoundsM.Width, plate.BoundsM.Height);
        double armorStopJ = thickness * footprintM2 * strengthJm3;
        plan.IncomingJ = incoming;
        plan.ThroughJ = Math.Max(0, incoming - armorStopJ);
        if (plate != null)
        {
            plan.PlateId = plate.SlotId;
            plan.PlateStopJ = armorStopJ;
            plan.FootprintM2 = footprintM2;
            plan.PlateFaceM2 = Math.Max(plate.BoundsM.Width, plate.BoundsM.Height) * Math.Max(s.Slice.DepthM, 1e-6);
        }

        if (hit is BlastHit)
        {
            // Spread over every slot, more to the heavy ones and the ones nearer the burst, with some scatter.
            double length = Math.Max(s.Slice.WidthM, 1e-3);
            double enterAt = plate != null ? plateT : 0;
            // Replay only: the burst sits its standoff out from where the line meets the ship.
            double hullT = plate != null ? plateT
                : s.AllBounds().Select(r => RayEnters(r, origin, dir, out double e) ? e : double.MaxValue).DefaultIfEmpty(0).Min();
            plan.Burst = origin + dir * ((hullT < double.MaxValue ? hullT : 0) - Math.Max(((BlastHit)hit).StandoffM, MinBlastStandoffM));
            plan.Shares = new Dictionary<Slot, double>();
            double total = 0;
            foreach (var slot in s.Slots)
            {
                var c = slot.Center;
                double depth = Math.Max(0, (c.X - origin.X) * dir.X + (c.Y - origin.Y) * dir.Y - enterAt);
                double w = slot.MassKg * (0.5 + rng.NextDouble()) / (1 + depth / length);
                plan.Shares[slot] = w;
                total += w;
            }
            if (total > 0)
                foreach (var slot in s.Slots)
                    plan.Shares[slot] /= total;
            return plan;
        }

        var hits = new List<(Slot slot, double t)>();
        foreach (var slot in s.Slots)
        {
            double first = double.MaxValue, last = 0;
            foreach (var b in slot.Bounds)
                if (RaySpan(b, origin, dir, out double t, out double exit))
                    (first, last) = (Math.Min(first, t), Math.Max(last, exit));
            if (first < double.MaxValue)
            {
                hits.Add((slot, first));
                plan.Spans[slot] = (origin + dir * first, origin + dir * last);
            }
        }
        // Ties (blocks entered at the same distance) keep scene order, so the order never depends on the sort.
        plan.Path = hits.Select((h, i) => (h, i)).OrderBy(x => x.h.t).ThenBy(x => x.i).Select(x => x.h.slot).ToList();

        // The line passed between components (through no more than the thin struts of the structural supports, which the plan
        // draws in the gaps): the hit lands on one, picked by mass, after the struts.
        var parts = s.Slots.Where(slot => !ShipSupports.IsSupportSlot(slot.Id)).ToList();
        if (plan.Path.All(slot => ShipSupports.IsSupportSlot(slot.Id)) && parts.Count > 0)
        {
            var picked = PickByMass(parts, rng);
            plan.Path.Add(picked);
            var from = plan.ArmorSpan?.To ?? origin;
            plan.Spans[picked] = (from, picked.Center);
        }

        if (hit is KineticHit { InternalBurst: { } burst } kinetic)
        {
            plan.InternalBurst = burst;
            plan.Origin = origin;
            plan.Dir = dir;
            plan.EntryT = plate != null ? plateT : plan.Path.Count > 0 ? AlongLine(plan, plan.Spans[plan.Path[0]].From) : 0;
            plan.FuzeTravelM = kinetic.RelativeVelocityMs.Length * Math.Max(0, burst.FuzeDelayS);
            plan.BurstScatter = new Dictionary<Slot, double>();
            foreach (var slot in s.Slots)
                plan.BurstScatter[slot] = 0.5 + rng.NextDouble();
            plan.OutsideBurst = PlanHit(s, new BlastHit(hit.Impact, burst.EnergyJ, 0, hit.SourceId), seed, index);
        }
        return plan;
    }

    /// <summary>Distance of <paramref name="point"/> along the plan's line from its origin.</summary>
    static double AlongLine(Plan plan, Vec2d point) => (point.X - plan.Origin.X) * plan.Dir.X + (point.Y - plan.Origin.Y) * plan.Dir.Y;

    /// <summary>Spends the plan's energy on the slots; adds the hit's path to <paramref name="rays"/> when given.</summary>
    void Deposit(Scene s, Plan plan, List<ReplayRay>? rays)
    {
        if (rays != null && plan.ArmorSpan is { } armor && plan.Shares == null && plan.IncomingJ > 0)
            rays.Add(Ray(armor.From, armor.To, plan.IncomingJ));
        double remaining = plan.ThroughJ;
        double wreckJPerKg = plan.Kinetic ? _kineticWreckJPerKg : _wreckJPerKg;
        if (plan.PlateId != null && s.ArmorHealth.TryGetValue(plan.PlateId, out float plateHealth))
        {
            // A damaged plate soaks in proportion to what is left of it (0 is an open hole), and loses the area the hit
            // removes, so a breach stays open for the next hit.
            double soaks = Math.Min(plan.IncomingJ, plan.PlateStopJ * plateHealth);
            remaining = Math.Max(0, plan.IncomingJ - plan.PlateStopJ * plateHealth);
            if (soaks > 0 && plan.PlateStopJ > 0)
            {
                double lost = soaks / plan.PlateStopJ * Math.Min(1, plan.FootprintM2 / plan.PlateFaceM2);
                float after = (float)(plateHealth - lost);
                s.ArmorHealth[plan.PlateId] = after <= 1e-6f ? 0f : Math.Clamp(after, 0f, 1f);
            }
        }
        remaining += plan.SpallJ;
        if (remaining <= 0)
        {
            // The armour stopped the penetrator: its filler goes off on the hull.
            if (plan.OutsideBurst != null)
                Deposit(s, plan.OutsideBurst, rays);
            return;
        }
        if (plan.Shares != null)
        {
            foreach (var slot in s.Slots)
            {
                double share = remaining * plan.Shares[slot];
                if (rays != null && share > 0)
                    rays.Add(Ray(plan.Burst, slot.Center, share));
                Wreck(s, slot, share, wreckJPerKg);
            }
            return;
        }
        double stopT = double.MaxValue;
        foreach (var slot in plan.Path)
        {
            var (from, to) = plan.Spans[slot];
            if (rays != null)
                rays.Add(Ray(from, to, remaining));
            // A structural support's strut is cut by what passes through it, but too thin to slow it.
            double spent = Wreck(s, slot, remaining, wreckJPerKg);
            if (!ShipSupports.IsSupportSlot(slot.Id))
                remaining -= spent;
            if (remaining <= 0)
            {
                if (plan.InternalBurst != null)
                    stopT = AlongLine(plan, (from + to) * 0.5);
                break;
            }
        }
        if (plan.InternalBurst != null)
            DepositInternalBurst(s, plan, stopT, rays);
    }

    /// <summary>
    /// A penetrator's filler goes off inside the hull: where the penetrator is after its fuze delay, or sooner where it
    /// stopped (half way through the component that stopped it) or where it leaves the last component on its line. Its
    /// energy (yield plus fragments) is spread over every slot, more to the heavy ones and the ones nearer the burst,
    /// with some scatter; no armour is in the way. Wrecks at the blast wreck energy.
    /// </summary>
    void DepositInternalBurst(Scene s, Plan plan, double stopT, List<ReplayRay>? rays)
    {
        double exitT = plan.Path.Count > 0 ? plan.Path.Max(slot => AlongLine(plan, plan.Spans[slot].To)) : plan.EntryT;
        double t = Math.Min(Math.Min(plan.EntryT + plan.FuzeTravelM, stopT), exitT);
        var point = plan.Origin + plan.Dir * t;
        double length = Math.Max(s.Slice.WidthM, 1e-3);

        var weights = new Dictionary<Slot, double>();
        double total = 0;
        foreach (var slot in s.Slots)
        {
            double w = slot.MassKg * plan.BurstScatter![slot] / (1 + (slot.Center - point).Length / length);
            weights[slot] = w;
            total += w;
        }
        if (total <= 0)
            return;

        double energy = Math.Max(0, plan.InternalBurst!.EnergyJ);
        foreach (var slot in s.Slots)
        {
            double share = energy * weights[slot] / total;
            if (rays != null && share > 0)
                rays.Add(Ray(point, slot.Center, share));
            Wreck(s, slot, share, _wreckJPerKg);
        }
    }

    static ReplayRay Ray(Vec2d from, Vec2d to, double energyJ) => new(new Vec3d(from.X, from.Y, 0), new Vec3d(to.X, to.Y, 0), energyJ);

    /// <summary>Spends up to <paramref name="energyJ"/> wrecking a slot; returns the energy it took.</summary>
    double Wreck(Scene s, Slot slot, double energyJ, double wreckJPerKg)
    {
        float health = s.Health[slot.Id];
        if (health <= 0 || energyJ <= 0)
            return 0;
        double wholeJ = slot.MassKg * (slot.IsCrew ? _crewWreckJPerKg ?? wreckJPerKg : wreckJPerKg);
        double taken = Math.Min(energyJ, health * wholeJ);
        float after = (float)(health - taken / wholeJ);
        s.Health[slot.Id] = after <= 1e-6f ? 0f : Math.Clamp(after, 0f, 1f);
        return taken;
    }

    static Slot PickByMass(List<Slot> slots, Pcg32Random rng)
    {
        double total = slots.Sum(x => x.MassKg);
        double roll = rng.NextDouble() * total;
        foreach (var slot in slots)
        {
            roll -= slot.MassKg;
            if (roll < 0)
                return slot;
        }
        return slots[^1];
    }

    /// <summary>Slab test: true when the ray from <paramref name="origin"/> along <paramref name="dir"/> enters the rectangle; <paramref name="t"/> is the distance (0 when it starts inside).</summary>
    static bool RayEnters(Rect2d r, Vec2d origin, Vec2d dir, out double t) => RaySpan(r, origin, dir, out t, out _);

    /// <summary><see cref="RayEnters"/>, also giving the distance <paramref name="exit"/> where the ray leaves the rectangle.</summary>
    static bool RaySpan(Rect2d r, Vec2d origin, Vec2d dir, out double t, out double exit)
    {
        double tMin = 0, tMax = double.MaxValue;
        t = 0;
        exit = 0;
        if (!Slab(origin.X, dir.X, r.X, r.MaxX, ref tMin, ref tMax) || !Slab(origin.Y, dir.Y, r.Y, r.MaxY, ref tMin, ref tMax))
            return false;
        t = tMin;
        exit = tMax;
        return true;
    }

    static bool Slab(double o, double d, double min, double max, ref double tMin, ref double tMax)
    {
        if (Math.Abs(d) < 1e-12)
            return o >= min && o <= max;
        double t1 = (min - o) / d, t2 = (max - o) / d;
        if (t1 > t2)
            (t1, t2) = (t2, t1);
        tMin = Math.Max(tMin, t1);
        tMax = Math.Min(tMax, t2);
        return tMin <= tMax;
    }

    /// <summary>A component slot: its blocks combined (mass summed).</summary>
    sealed class Slot
    {
        public required string Id;
        public bool IsCrew;
        public double MassKg;
        public List<Rect2d> Bounds = new();

        /// <summary>Mass-weighted centre of the slot's blocks.</summary>
        public Vec2d Center;
    }

    sealed class Scene : IDamageScene
    {
        public SceneSlice Slice { get; }
        public Dictionary<string, MaterialProfile> Materials { get; }
        public List<Slot> Slots { get; } = new();
        public List<SceneBlock> Armor { get; } = new();
        /// <summary>A ship's flat top and bottom plates (<see cref="Scene3D.Plates"/>); null where the scene has none.</summary>
        public ArmorPlate3D? Dorsal { get; }
        public ArmorPlate3D? Ventral { get; }
        public Dictionary<string, float> Health { get; } = new();
        /// <summary>Armour plate health by slot id: what the prior state names, 1 for the rest.</summary>
        public Dictionary<string, float> ArmorHealth { get; } = new();
        readonly ShipDamageState? _prior;
        public string SceneHash { get; }

        /// <summary>Whether a result reports this plate: only when the prior state names it (as Pulsar's does for every plate).</summary>
        public bool ReportsArmor(string plateId) => _prior != null && _prior.HealthBySlot.ContainsKey(plateId);

        public Scene(ShipScene scene, ShipDamageState? prior)
        {
            SceneHash = scene.SceneHash;
            _prior = prior;
            Slice = scene.Slices[0];
            Materials = scene.Materials.ToDictionary(m => m.Key);
            if (scene.Kind == SceneKind.Ship)
            {
                Dorsal = scene.Geometry3D?.Plates.FirstOrDefault(p => p.Zone == HullZone.Dorsal);
                Ventral = scene.Geometry3D?.Plates.FirstOrDefault(p => p.Zone == HullZone.Ventral);
            }
            var byId = new Dictionary<string, Slot>();
            var weighted = new Dictionary<string, Vec2d>();
            foreach (var block in Slice.Blocks)
            {
                if (block.Contents == BlockContents.Armor)
                {
                    Armor.Add(block);
                    continue;
                }
                if (!byId.TryGetValue(block.SlotId, out var slot))
                {
                    slot = new Slot { Id = block.SlotId, IsCrew = block.Contents == BlockContents.Crew };
                    byId[block.SlotId] = slot;
                    Slots.Add(slot);
                    weighted[block.SlotId] = Vec2d.Zero;
                }
                double mass = Math.Max(block.MassKg, 1);
                slot.MassKg += mass;
                slot.Bounds.Add(block.BoundsM);
                weighted[block.SlotId] += block.BoundsM.Center * mass;
            }
            foreach (var plate in Armor)
            {
                float plateHealth = 1f;
                if (prior != null && prior.HealthBySlot.TryGetValue(plate.SlotId, out var ph))
                    plateHealth = float.IsFinite(ph) ? Math.Clamp(ph, 0f, 1f) : 1f;
                ArmorHealth[plate.SlotId] = plateHealth;
            }
            foreach (var slot in Slots)
            {
                slot.Center = weighted[slot.Id] * (1 / slot.MassKg);
                float health = 1f;
                if (prior != null && prior.HealthBySlot.TryGetValue(slot.Id, out var h))
                    health = float.IsFinite(h) ? Math.Clamp(h, 0f, 1f) : 1f;
                Health[slot.Id] = health;
            }
        }

        public IEnumerable<Rect2d> AllBounds() => Armor.Select(a => a.BoundsM).Concat(Slots.SelectMany(x => x.Bounds));

        public void Dispose() { }
    }
}
