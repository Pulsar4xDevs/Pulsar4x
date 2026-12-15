using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid.PlanetImpact;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using GameEngine.Engine.Orders;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Colonies.Impact;

/// <summary>A rock thrown at a colony: its diameter and speed, straight down, landing <see cref="EastM"/>/<see cref="NorthM"/> from the layout's centre.</summary>
public sealed record ColonyImpactSpec(string Name, double RockDiameterM, double SpeedMs, double EastM, double NorthM)
{
    /// <summary>Stony asteroid density, kg/m³ (the planet model's impactor, 2865; verify).</summary>
    public const double RockDensityKgM3 = 2865;
    public double MassKg => Math.PI / 6 * RockDiameterM * RockDiameterM * RockDiameterM * RockDensityKgM3;
    public double EnergyJ => 0.5 * MassKg * SpeedMs * SpeedMs;
}

/// <summary>What happened to the installations one layout cell stands for.</summary>
/// <param name="DistanceM">Surface distance from the impact point to the cell's middle.</param>
/// <param name="Cause">What did it: "crater", "ejecta", "blast", "section" (the grid engine's own damage) or "" (untouched).</param>
public sealed record InstallationFate(IReadOnlyList<string> SlotIds, string Name, string Kind, double DistanceM, float HealthBefore, float HealthAfter, string Cause,
    double EjectaM, double BlastLoss, float? SectionHealth)
{
    public bool Destroyed => HealthAfter <= 0;
}

/// <summary>Wall time of <see cref="ColonyImpact.Run"/> by phase, seconds: building the site (layout, 3D site, place on the body), working out the damage, and writing it back onto the colony.</summary>
public sealed record ColonyImpactTimings(double SetupS, double DamageS, double WriteBackS)
{
    public double TotalS => SetupS + DamageS + WriteBackS;
}

/// <summary>What <see cref="ColonyImpact.Run"/> found and did.</summary>
public sealed record ColonyImpactOutcome(
    ColonyImpactSpec Spec,
    ColonySite3D Site,
    ColonySurfacePatch Patch,
    CraterMeasure Crater,
    double PlanetSimS,
    double PlanetWallS,
    int PlanetLevel,
    double PlanetBlockM,
    int PlanetLeaves,
    double[] ColumnM,
    double ColumnBinM,
    string SectionEngine,
    DamageStatus SectionStatus,
    double SectionWallS,
    double SectionScale,
    (double DepthM, double RadiusM) SectionCrater,
    IReadOnlyList<InstallationFate> Fates,
    long Killed,
    int InstallationsDamaged,
    int InstallationsDestroyed,
    long ReplaySequence)
{
    /// <summary>Wall time by phase.</summary>
    public ColonyImpactTimings Timings { get; init; } = new(0, 0, 0);

    /// <summary>Missing ground column at <paramref name="distanceM"/> from the impact point, metres (positive a hole, negative a pile).</summary>
    public double ColumnAt(double distanceM)
    {
        if (ColumnM.Length == 0 || !(ColumnBinM > 0))
            return 0;
        int k = (int)(distanceM / ColumnBinM);
        return k >= 0 && k < ColumnM.Length ? ColumnM[k] : 0;
    }
}

/// <summary>Settings of <see cref="ColonyImpact.Run"/>.</summary>
public sealed record ColonyImpactOptions
{
    /// <summary>Simulated time of the planet impact model, s: the transient crater (it still grows slowly after).</summary>
    public double PlanetSimS { get; init; } = 20;
    /// <summary>Wall-clock cap of the planet impact model, s.</summary>
    public double PlanetWallS { get; init; } = 240;
    /// <summary>Finest planet block, levels below 400 km; null: about the rock's radius, between 11 and 15.</summary>
    public int? PlanetLevel { get; init; }
    /// <summary>Run the grid engine section (SandSim, or the selected engine) and keep its Hit Replay.</summary>
    public bool Section { get; init; } = true;
    public string? SectionEngineId { get; init; } = DamageEngineRegistry.SandSimEngineId;
    /// <summary>Write the result onto the colony: installations damaged and destroyed, casualties, the colony's log and strike record.</summary>
    public bool Apply { get; init; } = true;
    /// <summary>Threads for the planet model; null: all.</summary>
    public int? Threads { get; init; }
    public ulong Seed { get; init; } = 1;
}

/// <summary>
/// Throws a rock at a colony (docs/plans/colony-impact.md). Three parts, each from code that exists:
/// <list type="number">
/// <item>The crater, from the planet impact model (<see cref="PlanetImpactSim"/>, Marie's whole-planet ring blocks) on a land
/// planet the size of the colony's body, with the colony's installations as surface loads in the blocks under them. Cells inside the
/// transient crater are destroyed; cells under the ejecta pile lose health by its thickness against their height.</item>
/// <item>The air blast, a Pulsar rule (the planet model has no air): loss = <see cref="BlastLossAtR5"/> × (r5 / d)³, r5 the 5 psi
/// radius of the impact energy as a surface burst (<see cref="R5KmPerCubeRootMt"/>). Only on a body with air.</item>
/// <item>A grid engine's look (SandSim): a vertical section through the impact point, scaled so the rock is 2 m
/// (<see cref="ColonyImpactSection"/>), its damage to the installations it cuts and its Hit Replay.</item>
/// </list>
/// Each cell's health is the lowest of the three, and every installation the cell stands for takes it. Casualties are the strike
/// rule's (<see cref="GroundStrike.LethalAreaM2"/>). The replay gets the colony's 3D site, the crater as its ground, the rock's path
/// and each installation's before and after (see <see cref="ReplayModel"/>).
/// </summary>
public static class ColonyImpact
{
    /// <summary>5 psi overpressure radius of a 1 Mt surface burst, km (from memory; verify).</summary>
    public const double R5KmPerCubeRootMt = 1.1;
    /// <summary>Health lost at the 5 psi radius.</summary>
    public const double BlastLossAtR5 = 0.8;
    public const double JPerMt = 4.184e15;
    /// <summary>Health losses below this are dropped.</summary>
    public const double MinLoss = 0.01;
    /// <summary>Regolith over the land planet's crust, metres.</summary>
    public const double LandSedimentM = 200;
    /// <summary>The land planet's crust as a share of its radius (Earth: 30 km of 6371; verify).</summary>
    public const double CrustShare = 30.0 / 6371;
    /// <summary>The land planet's core radius as a share of its radius (Earth: 3480 of 6371; verify).</summary>
    public const double CoreShare = 3480.0 / 6371;

    /// <summary>A planet of <paramref name="radiusM"/> with no ocean: iron core, mantle, crust and regolith, Earth's proportions.</summary>
    public static PlanetModel LandPlanet(double radiusM) => new(new[]
    {
        new PlanetLayer(PlanetModel.Iron, CoreShare * radiusM),
        new PlanetLayer(PlanetModel.Mantle, (1 - CrustShare) * radiusM),
        new PlanetLayer(PlanetModel.Crust, radiusM - LandSedimentM),
        new PlanetLayer(PlanetModel.Sediment, radiusM),
    });

    /// <summary>The finest planet level for a rock: blocks about its radius (400 km / 2^level), held to 11..15.</summary>
    public static int LevelFor(double rockDiameterM) => Math.Clamp((int)Math.Round(Math.Log2(400_000 / Math.Max(rockDiameterM / 2, 1))), 11, 15);

    /// <summary>The 5 psi radius of an impact of <paramref name="energyJ"/>, metres.</summary>
    public static double R5M(double energyJ) => R5KmPerCubeRootMt * 1000 * Math.Cbrt(Math.Max(0, energyJ) / JPerMt);

    /// <summary>Health lost to the air blast at <paramref name="distanceM"/> (0 with no air).</summary>
    public static double BlastLoss(double energyJ, double distanceM, bool air)
    {
        if (!air)
            return 0;
        double r5 = R5M(energyJ);
        return Math.Clamp(BlastLossAtR5 * Math.Pow(r5 / Math.Max(distanceM, 1), 3), 0, 1);
    }

    /// <summary>Health lost to an ejecta pile <paramref name="pileM"/> thick on a facility <paramref name="heightM"/> tall.</summary>
    public static double EjectaLoss(double pileM, double heightM) => Math.Clamp(pileM / Math.Max(heightM, 1), 0, 1);

    public static ColonyImpactOutcome Run(Entity colony, ColonyImpactSpec spec, ColonyImpactOptions? options = null)
    {
        options ??= new ColonyImpactOptions();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The colony has no installations.", nameof(colony));
        var game = colony.Manager.Game;
        var data = game.StartingGameData;
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        var layout = ColonyLayoutBuilder.Build(instances, data);
        var site = ColonySite3DBuilder.Build(layout, data, cargo);
        var patch = ColonySurfacePatch.Of(colony);
        var impact = new Vec3d(spec.EastM, spec.NorthM, 0);
        double energy = spec.EnergyJ;
        double setupS = clock.Elapsed.TotalSeconds;

        // ---- 1. The crater: the planet model with the colony on it.
        double farthest = site.Cells.Count == 0 ? 0 : site.Cells.Max(c => patch.SurfaceDistanceM(c.Centre, impact) + c.Max.X - c.Min.X);
        int level = options.PlanetLevel ?? LevelFor(spec.RockDiameterM);
        double block = 400_000.0 / (1 << level);
        double expectedR = ColonyImpactSection.CraterDiametersPerRock * spec.RockDiameterM / 2;
        // Fine blocks over the expected crater and, within reason (about 60 fine blocks), out to the colony's far side.
        double refine = Math.Max(3 * expectedR, Math.Min(farthest, 60 * block));
        var loads = new List<SurfaceLoad>();
        foreach (var cell in site.Cells)
        {
            double d = patch.SurfaceDistanceM(cell.Centre, impact);
            double above = cell.Pieces.Where(p => p.Max.Z > 0).Sum(p => p.MassKg);
            if (above > 0)
                loads.Add(new SurfaceLoad(d, above));
        }
        var config = new PlanetImpactConfig
        {
            MaxLevel = level,
            ImpactorMassKg = spec.MassKg,
            ImpactorRadiusM = spec.RockDiameterM / 2,
            ImpactSpeedMs = spec.SpeedMs,
            RefineRadiusM = refine,
            SurfaceLoads = loads,
            MaxSimTimeS = options.PlanetSimS,
            MaxWallS = options.PlanetWallS,
            Threads = options.Threads ?? Environment.ProcessorCount,
            ReportEvery = 500,
        };
        var sim = new PlanetImpactSim(config, LandPlanet(patch.BodyRadiusM));
        while (sim.Step())
        {
            if (sim.TimeS >= config.MaxSimTimeS || sim.WallS >= config.MaxWallS)
                break;
        }
        var crater = sim.Crater();
        int bins = (int)Math.Ceiling(Math.Max(farthest, 4 * Math.Max(crater.RadiusM, expectedR)) / block) + 1;
        var column = sim.MissingColumnM(block, bins);

        bool air = ColonySceneBuilder.Environment(colony, ColonySideCut.Of(layout)).AirPressurePa > 0;
        var planetHealth = new List<(SiteCell Cell, double D, double Pile, double Blast, float Health, string Cause)>();
        foreach (var cell in site.Cells)
        {
            double d = patch.SurfaceDistanceM(cell.Centre, impact);
            // The crater swallows a cell whose middle is inside it, or most of it.
            double half = Math.Min(cell.Max.X - cell.Min.X, cell.Max.Y - cell.Min.Y) / 2;
            int k = Math.Min(bins - 1, (int)(d / block));
            double pile = Math.Max(0, -column[k]);
            double blast = BlastLoss(energy, d, air);
            // Below a per cent of health lost, nothing is counted (a window rattled kilometres away).
            if (blast < MinLoss)
                blast = 0;
            double ejecta = EjectaLoss(pile, cell.Max.Z);
            if (ejecta < MinLoss)
                ejecta = 0;
            float health;
            string cause;
            if (crater.RadiusM > 0 && d - half < crater.RadiusM)
                (health, cause) = (0f, "crater");
            else
            {
                double keep = (1 - ejecta) * (1 - blast);
                health = (float)Math.Clamp(keep, 0, 1);
                if (health < 0.01f)
                    health = 0;
                cause = health >= 0.999f ? "" : ejecta >= blast ? "ejecta" : "blast";
            }
            planetHealth.Add((cell, d, pile, blast, health, cause));
        }

        // ---- 2. The grid engine's section through the impact point.
        string sectionEngine = "";
        var sectionStatus = DamageStatus.Completed;
        double sectionWall = 0, scale = 1;
        (double, double) sectionCrater = (0, 0);
        Dictionary<string, float>? sectionHealth = null;
        long sequence = -1;
        var fates = new List<InstallationFate>();
        long killed = (long)Math.Min(GroundStrike.LethalAreaM2(energy) * GroundStrike.UrbanDensityPerM2,
            colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.Population.Values.Sum() : 0);

        List<InstallationFate> Fates(IReadOnlyDictionary<string, float>? section)
        {
            var list = new List<InstallationFate>();
            foreach (var (cell, d, pile, blast, health, cause) in planetHealth)
            {
                float before = cell.SlotIds.Select(s => instances.BySlot.TryGetValue(s, out var c) ? c.HealthPercent : 1f).DefaultIfEmpty(1f).Min();
                float? fromSection = null;
                foreach (var slot in cell.SlotIds)
                    if (section != null && section.TryGetValue(slot, out var h))
                        fromSection = Math.Min(fromSection ?? 1f, h);
                float after = Math.Min(before, health);
                string why = cause;
                if (fromSection is float s && s < after)
                    (after, why) = (s, "section");
                if (after < 0.01f)
                    after = 0;
                list.Add(new InstallationFate(cell.SlotIds, cell.Name, cell.Kind, d, before, after, after < before ? why : "", pile, blast, fromSection));
            }
            return list;
        }

        string bodyName = patch.BodyName;
        string summary = FormattableString.Invariant($"Colony impact: {spec.Name}, {spec.RockDiameterM:0} m rock at {spec.SpeedMs / 1000:0.#} km/s on {colony.GetOwnersName()} ({bodyName})");
        if (options.Section)
        {
            var env = ColonySceneBuilder.Environment(colony, ColonySideCut.Of(layout));
            var section = ColonyImpactSection.Build(layout, data, cargo, spec.EastM, spec.NorthM, spec.RockDiameterM,
                ColonyImpactSection.SceneIdPrefix + colony.Id, env);
            scale = section.Scale;
            double r = spec.RockDiameterM / 2 * scale;
            var hit = new KineticHit(new ImpactGeometry(ColonySceneBuilder.SideSliceId, section.ToModel(0, section.Cut.TopM + 20), new Vec3d(0, -1, 0)),
                spec.MassKg * scale * scale * scale, new Vec3d(0, -spec.SpeedMs, 0), ColonySceneBuilder.RockMaterial, r, "rock:" + spec.Name);
            var health = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var b in section.Scene.Slices[0].Blocks)
                if (instances.BySlot.TryGetValue(b.SlotId, out var c))
                    health[b.SlotId] = c.HealthPercent;
            var names = site.Cells.SelectMany(c => c.SlotIds.Select(s => (s, c.Name))).GroupBy(x => x.s).ToDictionary(g => g.Key, g => g.First().Name);
            var request = new BodyDamageRequest(section.Scene, health, null, new DamageEvent[] { hit }, options.Seed, colony.StarSysDateTime, colony.Id,
                colony.GetOwnersName(), colony.FactionOwnerID, true, summary,
                slot => slot == ColonySceneBuilder.RegolithSlot ? "Regolith" : slot == ColonySceneBuilder.RockSlot ? "Bedrock" : names.TryGetValue(slot, out var n) ? n : slot,
                options.SectionEngineId)
            {
                DecorateReplay = record =>
                {
                    var section2 = record.Slots.ToDictionary(s => s.SlotId, s => s.HealthAfter);
                    fates = Fates(section2);
                    var replay = ReplayModel(record.Replay, site, patch, impact, crater, column, block, fates, spec);
                    return record with { Replay = replay, Summary = summary };
                },
            };
            var outcome = game.Damage.ResolveBody(request);
            sectionEngine = outcome.Result.EngineId;
            sectionStatus = outcome.Result.Status;
            sectionWall = outcome.WallTime.TotalSeconds;
            sequence = outcome.ReplaySequence;
            sectionHealth = outcome.Result.Components.Where(c => instances.BySlot.ContainsKey(c.SlotId))
                .ToDictionary(c => c.SlotId, c => c.Destroyed ? 0f : c.NewHealth);
            sectionCrater = ColonyImpactSection.CraterOf(section.HoleProfile(outcome.Result.Replay), 0.25 * spec.RockDiameterM);
        }
        fates = Fates(sectionHealth);
        double damageS = clock.Elapsed.TotalSeconds - setupS;

        // ---- 3. Back onto the colony.
        int damaged = 0, destroyed = 0;
        if (options.Apply)
        {
            var changes = new List<ComponentDamage>();
            foreach (var f in fates.Where(f => f.HealthAfter < f.HealthBefore))
                foreach (var slot in f.SlotIds)
                    if (instances.BySlot.TryGetValue(slot, out var c))
                        changes.Add(new ComponentDamage(slot, c.HealthPercent, Math.Min(c.HealthPercent, f.HealthAfter), f.HealthAfter <= 0));
            var result = new DamageResult(DamageStatus.Completed, "colony-impact", changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>());
            var applied = DamageResultApplier.Apply(colony, result);
            damaged = applied.ComponentsDamaged;
            destroyed = applied.ComponentsDestroyed;
            if (killed > 0 && info != null)
                ColonyNeeds.Remove(info, killed);
            if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var record))
            {
                record = new ColonyStrikeDB();
                colony.SetDataBlob(record);
            }
            record.LastStrikeAt = colony.StarSysDateTime;
            record.Impacts += 1;
            record.Casualties += killed;
            record.InstallationsDestroyed += destroyed;
            ShipLogBook.Add(colony, ShipLogBook.BookOf(colony), new ShipLogEntry
            {
                At = colony.StarSysDateTime,
                Kind = Pulsar4X.Api.ShipLogKind.Own,
                OtherEntityId = -1,
                Text = FormattableString.Invariant(
                    $"Struck by a {spec.RockDiameterM:0} m rock at {spec.SpeedMs / 1000:0.#} km/s ({energy / JPerMt:0.###} Mt): crater {2 * crater.RadiusM:0} m across, {crater.DepthM:0} m deep; {damaged} installations damaged, {destroyed} destroyed, {killed} killed."),
                ReplaySequence = sequence,
                Category = Pulsar4X.Api.LogCategory.Incoming,
            });
        }
        double writeS = clock.Elapsed.TotalSeconds - setupS - damageS;
        return new ColonyImpactOutcome(spec, site, patch, crater, sim.TimeS, sim.WallS, level, block, sim.Grid.Count, column, block,
            sectionEngine, sectionStatus, sectionWall, scale, sectionCrater, fates, killed, damaged, destroyed, sequence)
        {
            Timings = new ColonyImpactTimings(setupS, damageS, writeS),
        };
    }

    /// <summary>Ground tiles across, for the X-ray's crater surface.</summary>
    public const int GroundTiles = 40;

    /// <summary>
    /// <paramref name="engine"/>'s replay with Pulsar's own 3D picture of the colony added: <see cref="DamageReplay.Model"/> the site's
    /// pieces as boxes (one module per piece, its installation's slot) on the ground after the impact (a grid of plates over the
    /// crater, each lowered by the missing column under it; plates in the hole marked hit); the rock's path as a ray; an impact
    /// event with the crater; every installation's before and after (<see cref="DamageReplay.Modules"/>) and a last frame with them.
    /// Metres, real size, +X east, +Y north, +Z up.
    /// </summary>
    public static DamageReplay ReplayModel(DamageReplay? engine, ColonySite3D site, ColonySurfacePatch patch, Vec3d impact, CraterMeasure crater, double[] column, double binM,
        IReadOnlyList<InstallationFate> fates, ColonyImpactSpec spec)
    {
        double half = Math.Max(Math.Max(site.LengthM, site.WidthM) / 2, 1.3 * crater.RadiusM + Math.Max(Math.Abs(impact.X), Math.Abs(impact.Y)));
        var verts = new List<Vec3d>();
        int n = GroundTiles;
        double Z(double x, double y)
        {
            double d = Math.Sqrt((x - impact.X) * (x - impact.X) + (y - impact.Y) * (y - impact.Y));
            int k = (int)(d / binM);
            double z = k < column.Length ? -column[k] : 0;
            return z - patch.CurvatureDropM(Math.Sqrt(x * x + y * y));
        }
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                double x = -half + 2 * half * i / n, y = -half + 2 * half * j / n;
                verts.Add(new Vec3d(x, y, Z(x, y)));
            }
        var plates = new List<ReplayPlate3D>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                var mid = (verts[a] + verts[d]) * 0.5;
                double dist = Math.Sqrt((mid.X - impact.X) * (mid.X - impact.X) + (mid.Y - impact.Y) * (mid.Y - impact.Y));
                bool hole = crater.RadiusM > 0 && dist < crater.RadiusM;
                foreach (var (p, q, r) in new[] { (a, b, d), (a, d, c) })
                {
                    var u = verts[q] - verts[p];
                    var v = verts[r] - verts[p];
                    var nrm = new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X).Normalized();
                    plates.Add(new ReplayPlate3D(p, q, r, nrm, hole ? "Crater" : "Ground", hole ? "Crater" : "Ground", false, 0,
                        ColonySceneBuilder.RegolithMaterial, 0, hole ? 80 : 20, null, hole ? 1 : 0));
                }
            }
        var modules = new List<ReplayModule3D>();
        foreach (var cell in site.Cells)
            foreach (var p in cell.Pieces)
            {
                double drop = patch.CurvatureDropM(Math.Sqrt(p.Centre.X * p.Centre.X + p.Centre.Y * p.Centre.Y));
                string units = cell.SlotIds.Count > 1 ? $" x{cell.SlotIds.Count}" : "";
                modules.Add(new ReplayModule3D(p.SlotId, $"{cell.Name}{units} ({p.ZoneId}, {p.Rise})", cell.Kind,
                    new Vec3d(p.Min.X, p.Min.Y, p.Min.Z - drop), new Vec3d(p.Max.X, p.Max.Y, p.Max.Z - drop), 100));
            }
        var model = new ReplayModel3D(verts, plates, modules, 2 * half, 2 * half, Math.Max(site.TopM, 1));

        var frames = new List<ReplayFrame>(engine?.Frames ?? Array.Empty<ReplayFrame>());
        double end = frames.Count > 0 ? frames[^1].TimeS : 0;
        double t0 = 0, tHit = Math.Max(end, 1e-3) * 0.2;
        var top = new Vec3d(impact.X - 0.3 * half, impact.Y - 0.2 * half, 0.8 * half);
        var ray = new ReplayRay(top, impact, spec.EnergyJ) { Kind = "shell", StartS = t0, EndS = tHit };
        var before = new Dictionary<string, float>(StringComparer.Ordinal);
        var after = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var f in fates)
            foreach (var s in f.SlotIds)
            {
                before[s] = f.HealthBefore;
                after[s] = f.HealthAfter;
            }
        frames.Insert(0, new ReplayFrame(0, before, new[] { ray }));
        frames.Add(new ReplayFrame(Math.Max(end, tHit) + 1e-3, after));
        string note = FormattableString.Invariant($"CRATER {2 * crater.RadiusM:0} m x {crater.DepthM:0} m");
        var ev = new ReplayShotEvent(tHit, "Impact", impact, null, 90, 0, 0, 0, true, spec.SpeedMs, 0, note, null);
        var shot = new ReplayShot(0, 0, Math.Max(end, tHit), FormattableString.Invariant($"{spec.RockDiameterM:0} m rock"), "kinetic", "Impact",
            null, 0, 0, 0, false, new[] { ev }, 0);
        // One row per cell, under the slot its 3D pieces carry (the cell's first installation); the cell's others share its fate.
        var status = fates.Where(f => f.SlotIds.Count > 0)
            .Select(f => new ReplayModuleStatus(f.SlotIds[0], 100 * f.HealthBefore, 100 * f.HealthAfter, 100, false, false, false)).ToList();
        var replay = engine ?? new DamageReplay(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>());
        return replay with { Frames = frames, Model = model, Shots = new[] { shot }, Modules = status };
    }
}
