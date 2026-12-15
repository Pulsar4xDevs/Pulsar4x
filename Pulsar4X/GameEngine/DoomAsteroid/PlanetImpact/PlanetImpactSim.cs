using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Pulsar4X.DoomAsteroid.PlanetImpact;

/// <summary>Settings for <see cref="PlanetImpactSim"/>. The defaults are the whole-Earth run.</summary>
public sealed record PlanetImpactConfig
{
    /// <summary>Coarse (root) block edge. 400 km blocks, 17 across r and 34 along z, hold the planet and 430 km of space.</summary>
    public double RootSizeM { get; init; } = 400_000;
    public int RootsR { get; init; } = 17;
    public int RootsZ { get; init; } = 34;
    /// <summary>Deepest split. 11 gives 195 m fine blocks (400 km / 2^11).</summary>
    public int MaxLevel { get; init; } = 11;

    public double ImpactorMassKg { get; init; } = 1.5e12;
    public double ImpactorRadiusM { get; init; } = 500;
    public double ImpactSpeedMs { get; init; } = 17000;

    public double Cfl { get; init; } = 0.3;
    /// <summary>Material in an empty-space block whose centre is this high over the original surface leaves the grid as ballistic ejecta.</summary>
    public double BallisticAltitudeM { get; init; } = 10_000;
    /// <summary>Dynamic pressure (rho v^2), or pressure change from the undisturbed state, at which a block wants level 1; each
    /// further level needs 4 times more.</summary>
    public double ActivityFloorPa { get; init; } = 1e4;
    /// <summary>A shock past this pressure leaves rock damaged (weak, see <see cref="DamagedCohesionPa"/>).</summary>
    public double DamagePa { get; init; } = 1e8;
    public double DamagedCohesionPa { get; init; } = 1e5;
    public double DamagedFriction { get; init; } = 0.6;
    /// <summary>A block settles when it and its neighbours stay below this speed for <see cref="SettleAfterS"/> (and at least three
    /// sound crossings of the block).</summary>
    public double CalmSpeedMs { get; init; } = 0.5;
    public double SettleAfterS { get; init; } = 5;
    public double SpeedCapMs { get; init; } = 40_000;
    /// <summary>Heat above this (J/kg, about four times what vaporises rock) is radiated away: it leaves the ledger as
    /// <see cref="PlanetImpactSim.RadiatedEnergy"/>. It stops a nearly empty block holding a huge energy per kilogram.</summary>
    public double MaxHeatJkg { get; init; } = 5e7;
    public int RegridEvery { get; init; } = 2;
    /// <summary>A block holding less than this fraction of its reference mass takes its present mass as its new reference.</summary>
    public double EmptiedFraction { get; init; } = 0.25;

    public double MaxSimTimeS { get; init; } = 6 * 3600;
    public double MaxWallS { get; init; } = 3 * 3600;
    public long MaxSteps { get; init; } = long.MaxValue;
    public int Threads { get; init; } = Environment.ProcessorCount;
    /// <summary>Steps between progress lines and crater measurements.</summary>
    public int ReportEvery { get; init; } = 200;

    /// <summary>
    /// Radius round the contact point split to <see cref="MaxLevel"/> before the first step, metres. Null: three impactor radii.
    /// Wider keeps fine blocks under something on the surface (a colony) that the shock alone would leave coarse.
    /// </summary>
    public double? RefineRadiusM { get; init; }

    /// <summary>
    /// Mass standing on the surface (a colony's installations), each added to the ground block under it as part of the
    /// undisturbed planet (to its mass and its reference, so it starts at rest). Rings round the impact line, as everything here is.
    /// Null or empty: none.
    /// </summary>
    public IReadOnlyList<SurfaceLoad>? SurfaceLoads { get; init; }
}

/// <summary>Mass <paramref name="MassKg"/> on the surface <paramref name="DistanceM"/> from the impact point along the surface, of <paramref name="Species"/>.</summary>
public sealed record SurfaceLoad(double DistanceM, double MassKg, int Species = PlanetModel.Crust);

/// <summary>
/// Ejecta in flight above the grid: rings of material on Kepler paths. Ejecta that land in the same 0.001 rad of polar angle in
/// the same 5 s share one parcel, which lands at the end of those 5 s with their summed mass, energy and momentum.
/// </summary>
public sealed class Parcel
{
    public const double ThetaBin = 1e-3, TimeBinS = 5;
    public readonly long[] Mass = new long[Block.S];
    public readonly long[] Tag = new long[Block.TagKinds * Block.S];
    public long Energy;
    public double LandTimeS, LandTheta, MomR, MomZ;
    public long Sequence;
    public long TotalMass
    {
        get
        {
            long m = 0;
            foreach (long x in Mass) m += x;
            return m;
        }
    }
}

/// <summary>One line of progress.</summary>
public sealed record PlanetImpactSample(long Step, double TimeS, double Dt, int Leaves, int FineLeaves, int ActiveFine, int ActiveCoarse,
    int Parcels, CraterMeasure Crater, double WallS);

/// <summary>A crater measured by missing mass (see <see cref="PlanetImpactSim.MissingColumnM"/>): depth and rim height in metres of
/// solid column, radius along the surface, volume of missing solid.</summary>
public sealed record CraterMeasure(double DepthM, double RadiusM, double RimM, double VolumeM3)
{
    public override string ToString() => $"depth {DepthM:F0} m r {RadiusM:F0} m rim {RimM:F0} m vol {VolumeM3 / 1e9:F2} km3";
}

/// <summary>
/// A whole-planet impact on an adaptive grid of blocks: coarse 400 km blocks for the planet, split down to fine blocks where
/// things move fast and merged back once they settle. The planet is axisymmetric about the impact line (a vertical impact), so a
/// 2D (r, z) grid holds the whole 3D planet. Physics: a finite-volume HLLC solver with a linear equation of state plus a thermal
/// term, gravity, a Coulomb shear limit for rock strength, ballistic ejecta above 10 km, and tags for damaged, melted and
/// vaporised mass. Mass and energy move in whole units, so the ledger closes exactly. Deterministic for any thread count.
/// See docs/plans/planet-impact-adaptive-blocks.md.
/// </summary>
public sealed class PlanetImpactSim
{
    public PlanetImpactConfig Config { get; }
    public PlanetModel Planet { get; }
    public BlockGrid Grid { get; }

    public double TimeS { get; private set; }
    public long Steps { get; private set; }
    public double WallS => _wall.Elapsed.TotalSeconds;
    readonly Stopwatch _wall = new();

    // The ledger. Mass in = blocks + in flight + escaped + orbiting; energy in = blocks + settled + in flight + escaped +
    // orbiting + vacuum - gravity work (the energy gravity has given).
    public Int128 MassIn { get; private set; }
    public Int128 EnergyIn { get; private set; }
    public long ImpactorMassUnits { get; private set; }
    public readonly long[] EscapedMass = new long[Block.S];
    public readonly long[] OrbitMass = new long[Block.S];
    public readonly long[] EscapedTag = new long[Block.TagKinds * Block.S];
    public long EscapedEnergy, OrbitEnergy, VacuumEnergy, RadiatedEnergy;
    public Int128 GravityWork;
    /// <summary>The part of <see cref="GravityWork"/> given to ejecta on their fall back to the surface.</summary>
    public Int128 LandingGravityWork;
    public long EjectedMass, LandedMass;

    // Peaks.
    public int PeakLeaves, PeakFineLeaves, PeakActiveFine, PeakActiveCoarse, PeakParcels, DeepestLevelSeen;
    public long Splits, Merges, SettledBlocks, Rereferenced;
    /// <summary>The crater at the last report, and the largest value of each of its numbers so far (the transient crater).</summary>
    public CraterMeasure LastCrater { get; private set; } = new(0, 0, 0, 0);
    public CraterMeasure MaxCrater { get; private set; } = new(0, 0, 0, 0);
    public double MaxCraterAtS { get; private set; }
    public readonly List<PlanetImpactSample> Samples = new();

    readonly PriorityQueue<Parcel, (double, long)> _parcels = new();
    readonly Dictionary<(long, long), Parcel> _parcelBins = new();
    long _parcelSeq;
    public int ParcelsInFlight => _parcels.Count;
    public IEnumerable<Parcel> InFlight => _parcels.UnorderedItems.Select(x => x.Element);

    List<BlockFace>? _faces;
    BlockFace[] _f = Array.Empty<BlockFace>();
    int[] _cellStart = Array.Empty<int>();
    int[] _cellFaces = Array.Empty<int>();
    long[] _qm = Array.Empty<long>(), _qt = Array.Empty<long>(), _qe = Array.Empty<long>();
    double[] _pa = Array.Empty<double>(), _pb = Array.Empty<double>(); // momentum flux (n, t) for A and for B
    double[] _jt = Array.Empty<double>();
    bool[] _active = Array.Empty<bool>();
    readonly ParallelOptions _par;

    public TextWriter? Log { get; set; }

    public PlanetImpactSim(PlanetImpactConfig config, PlanetModel? planet = null)
    {
        Config = config;
        Planet = planet ?? PlanetModel.Earth();
        Grid = new BlockGrid(Planet, config.RootSizeM, config.RootsR, config.RootsZ, config.MaxLevel);
        _par = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, config.Threads) };
        if (config.ImpactorMassKg > 0) PlaceImpactor();
        if (config.SurfaceLoads is { Count: > 0 } loads) PlaceLoads(loads);
        MassIn = TotalMassNow();
        EnergyIn = TotalEnergyNow();
    }

    /// <summary>A planet left alone (no impactor), for the at-rest check.</summary>
    public static PlanetImpactSim AtRest(PlanetImpactConfig config) => new(config with { ImpactorMassKg = 0 });

    double SurfaceR => Planet.RadiusM;
    const double QuietSpeedMs = 1e-3;

    /// <summary>The block lies within <paramref name="radiusM"/> of the contact point (on the axis at the surface).</summary>
    bool InRefineZone(Block b, double radiusM)
    {
        double dr = Math.Max(0, b.R1), dz = Math.Max(0, Math.Max(b.Z1 - SurfaceR, SurfaceR - b.Z2));
        return Math.Sqrt(dr * dr + dz * dz) < radiusM;
    }

    void PlaceImpactor()
    {
        double radius = Config.ImpactorRadiusM;
        double z0 = SurfaceR + radius;
        double refine = Math.Max(Config.RefineRadiusM ?? 0, 3 * radius);
        // Fine blocks around the contact point, graded out by the one-level rule.
        bool any = true;
        while (any)
        {
            any = false;
            foreach (var b in new List<Block>(Grid.Leaves))
            {
                if (b.Level >= Config.MaxLevel) continue;
                double dr = Math.Max(0, b.R1), dz = Math.Max(0, Math.Max(b.Z1 - SurfaceR, SurfaceR - b.Z2));
                if (Math.Sqrt(dr * dr + dz * dz) < refine && Grid.Leaf(b.Level, b.I, b.J) != null)
                    any |= Grid.Split(b);
            }
        }
        double density = Config.ImpactorMassKg / (4.0 / 3.0 * Math.PI * radius * radius * radius);
        double v = Config.ImpactSpeedMs;
        foreach (var b in Grid.Leaves)
        {
            if (b.R1 > radius || b.Z2 < z0 - radius || b.Z1 > z0 + radius) continue;
            double vol = PlanetModel.RingVolumeInSphere(b.R1, b.R2, b.Z1, b.Z2, radius, z0);
            long m = (long)Math.Round(vol * density / BlockGrid.MassUnitKg);
            if (m == 0) continue;
            b.Mass[PlanetModel.Impactor] += m;
            b.MomZ -= m * BlockGrid.MassUnitKg * v;
            b.Energy += (long)Math.Round(0.5 * m * BlockGrid.MassUnitKg * v * v / BlockGrid.EnergyUnitJ);
            ImpactorMassUnits += m;
        }
        _faces = null;
    }

    /// <summary>Mass units each surface load added (rounded per block to whole units of <see cref="BlockGrid.MassUnitKg"/>).</summary>
    public long LoadMassUnits { get; private set; }

    void PlaceLoads(IReadOnlyList<SurfaceLoad> loads)
    {
        // Summed per block first, so many small loads in one block round once.
        var byBlock = new Dictionary<Block, double[]>();
        double rs = SurfaceR - 1;
        foreach (var load in loads)
        {
            if (!(load.MassKg > 0) || load.Species < 0 || load.Species >= Block.S) continue;
            double theta = load.DistanceM / SurfaceR;
            var b = Grid.LeafAt(rs * Math.Sin(theta), rs * Math.Cos(theta));
            if (b == null) continue;
            if (!byBlock.TryGetValue(b, out var kg)) byBlock[b] = kg = new double[Block.S];
            kg[load.Species] += load.MassKg;
        }
        foreach (var (b, kg) in byBlock.OrderBy(kv => kv.Key.Key))
        {
            for (int s = 0; s < Block.S; s++)
            {
                long m = (long)Math.Round(kg[s] / BlockGrid.MassUnitKg);
                if (m == 0) continue;
                b.Mass[s] += m;
                b.Ref[s] += m;
                LoadMassUnits += m;
            }
            Grid.SetReference(b);
        }
        _faces = null;
    }

    public Int128 TotalMassNow()
    {
        Int128 m = 0;
        foreach (var b in Grid.Leaves) m += b.TotalMass;
        foreach (var p in _parcels.UnorderedItems) m += p.Element.TotalMass;
        for (int s = 0; s < Block.S; s++) m += EscapedMass[s] + OrbitMass[s];
        return m;
    }

    public Int128 TotalEnergyNow()
    {
        Int128 e = 0;
        foreach (var b in Grid.Leaves) e += (Int128)b.Energy + b.Settled;
        foreach (var p in _parcels.UnorderedItems) e += p.Element.Energy;
        return e + EscapedEnergy + OrbitEnergy + VacuumEnergy + RadiatedEnergy - GravityWork;
    }

    /// <summary>True when nothing moves: no ejecta in flight and every block settled back to a reference state.</summary>
    public bool Resolved { get; private set; }

    // ---------------------------------------------------------------- topology

    void RebuildFaces()
    {
        var leaves = Grid.Leaves;
        _faces = Grid.BuildFaces();
        _f = _faces.ToArray();
        int nf = _f.Length, nc = leaves.Count;
        _qm = new long[nf * Block.S];
        _qt = new long[nf * Block.TagKinds * Block.S];
        _qe = new long[nf];
        _pa = new double[nf * 2];
        _pb = new double[nf * 2];
        _jt = new double[nf];
        _active = new bool[nf];
        var count = new int[nc + 1];
        foreach (var f in _f) { count[f.A.Index]++; count[f.B.Index]++; }
        _cellStart = new int[nc + 1];
        for (int c = 0; c < nc; c++) _cellStart[c + 1] = _cellStart[c] + count[c];
        _cellFaces = new int[_cellStart[nc]];
        var fill = (int[])_cellStart.Clone();
        for (int k = 0; k < nf; k++)
        {
            _cellFaces[fill[_f[k].A.Index]++] = k;
            _cellFaces[fill[_f[k].B.Index]++] = k;
        }

        // The undisturbed pressure at each face, and the gravity each block needs so the undisturbed planet stays exactly still.
        // The lower of the two sides: where a full block meets an emptied one the face is a free surface, and an average would
        // load the emptied block with half the full block's pressure, which its small reference mass then turns into a huge
        // buoyant push.
        var fr = new double[nc * 2];
        foreach (var f in _f)
        {
            f.PRefFace = Math.Min(RefFacePressure(f.A, f), RefFacePressure(f.B, f));
            double force = f.PRefFace * f.Area;
            fr[f.A.Index * 2 + f.Axis] -= force;
            fr[f.B.Index * 2 + f.Axis] += force;
        }
        foreach (var b in leaves)
        {
            if (b.RefMassKg <= 0) { b.GeffR = b.Gr; b.GeffZ = b.Gz; continue; }
            double rForce = fr[b.Index * 2] + b.PRef * 2 * Math.PI * (b.R2 - b.R1) * b.Size;
            b.GeffR = -rForce / b.RefMassKg;
            b.GeffZ = -fr[b.Index * 2 + 1] / b.RefMassKg;
        }
    }

    static double RefFacePressure(Block b, BlockFace f) =>
        Math.Max(0, b.PRef + b.RefMassKg / b.Volume * (b.Gr * (f.Rf - b.Rc) + b.Gz * (f.Zf - b.Zc)));

    // ---------------------------------------------------------------- the step

    /// <summary>Advances one time step. Returns false once resolved.</summary>
    public bool Step()
    {
        if (!_wall.IsRunning) _wall.Start();
        if (_faces == null) RebuildFaces();
        var leaves = Grid.Leaves;
        int nc = leaves.Count, nf = _f.Length;

        For(nc, c => Primitives(leaves[c]));

        // Faces that can carry anything: not both blocks at rest in their reference state, not both empty.
        var touched = new bool[nc];
        int activeFaces = 0;
        for (int k = 0; k < nf; k++)
        {
            var f = _f[k];
            bool on = !(f.A.Quiet && f.B.Quiet) && !(f.A.EmptyAtStart && f.B.EmptyAtStart);
            _active[k] = on;
            if (!on) continue;
            activeFaces++;
            touched[f.A.Index] = true;
            touched[f.B.Index] = true;
        }

        double dt = 60;
        for (int c = 0; c < nc; c++)
        {
            var b = leaves[c];
            if (!touched[c] || b.EmptyAtStart) continue;
            double speed = Math.Sqrt(b.Vr * b.Vr + b.Vz * b.Vz) + b.Cs;
            if (speed > 0) dt = Math.Min(dt, Config.Cfl * b.Size / speed);
        }
        if (_parcels.Count > 0 && activeFaces == 0)
            dt = Math.Max(dt, Math.Min(600, _parcels.Peek().LandTimeS - TimeS));

        if (activeFaces > 0)
        {
            For(nf, k => { if (_active[k]) Flux(k, dt); });
            ClampOutflow(leaves);
            For(nf, k => { if (_active[k]) TagFlux(k); });
            For(nf, k => { if (_active[k]) ShearImpulse(k, dt); });
            var gravity = new long[nc];
            var vacuum = new long[nc];
            var radiated = new long[nc];
            For(nc, c => { if (touched[c]) Apply(leaves[c], dt, out gravity[c], out vacuum[c], out radiated[c]); });
            for (int c = 0; c < nc; c++) { GravityWork += gravity[c]; VacuumEnergy += vacuum[c]; RadiatedEnergy += radiated[c]; }
        }

        TimeS += dt;
        Steps++;
        Launch(leaves);
        Land();
        Rereference(leaves);
        Settle(leaves, touched, dt);
        Count(leaves);
        if (Steps % Config.RegridEvery == 0) Regrid();
        if (Steps % Config.ReportEvery == 0) Report(dt);

        Resolved = _parcels.Count == 0 && AllQuiet();
        return !Resolved;
    }

    /// <summary>Parallel when the work is big enough to pay for it. Each index writes only its own outputs, so the result does
    /// not depend on the thread count.</summary>
    void For(int n, Action<int> body)
    {
        if (n < 4096 || _par.MaxDegreeOfParallelism == 1)
            for (int k = 0; k < n; k++) body(k);
        else Parallel.For(0, n, _par, body);
    }

    bool AllQuiet()
    {
        foreach (var b in Grid.Leaves)
            if (!b.AtReference() && !(b.TotalMass == 0 && b.TotalRef == 0)) return false;
        return true;
    }

    void Primitives(Block b)
    {
        long total = b.TotalMass;
        // Round-off motion under 1 mm/s in an otherwise undisturbed block is dropped (its energy stays), so it does not creep
        // out one block per step ahead of any real wave.
        if (b.Energy == 0 && (b.MomR != 0 || b.MomZ != 0) && b.Mass.AsSpan().SequenceEqual(b.Ref))
        {
            double limit = QuietSpeedMs * total * BlockGrid.MassUnitKg;
            if (b.MomR * b.MomR + b.MomZ * b.MomZ < limit * limit) b.MomR = b.MomZ = 0;
        }
        b.EmptyAtStart = total == 0;
        b.Quiet = b.AtReference();
        b.MassKg = total * BlockGrid.MassUnitKg;
        b.Rho = b.MassKg / b.Volume;
        if (total == 0)
        {
            b.Vr = b.Vz = b.P = b.Cs = b.EInt = b.Phi = b.Strength = 0;
            b.PDev = -b.PRef;
            return;
        }
        b.Vr = b.MomR / b.MassKg;
        b.Vz = b.MomZ / b.MassKg;
        double ke = 0.5 * (b.MomR * b.MomR + b.MomZ * b.MomZ) / b.MassKg;
        b.EInt = (b.Energy * BlockGrid.EnergyUnitJ - ke) / b.MassKg;
        double vol = 0, inverseK = 0, gamma = 0;
        for (int s = 0; s < Block.S; s++)
        {
            if (b.Mass[s] == 0) continue;
            var mat = PlanetModel.Materials[s];
            double kg = b.Mass[s] * BlockGrid.MassUnitKg;
            vol += kg / mat.Rho0;
            inverseK += kg / mat.Rho0 / mat.BulkPa;
            gamma += kg * mat.Gamma;
        }
        gamma /= b.MassKg;
        double k = vol / inverseK;
        double rho0 = b.MassKg / vol;
        b.Phi = vol / b.Volume;
        // Cold part: elastic about the undisturbed pressure, but it can only unload to zero, never pull (no tension); a
        // stretched or broken-up block then has only its thermal pressure, like a gas.
        b.P = Math.Max(0, b.PEq + Math.Max(k * (b.Phi - 1), -b.PEq) + gamma * b.Rho * b.EInt);
        b.PDev = b.P - b.PRef;
        b.Cs = Math.Sqrt(k / rho0 + gamma * (gamma + 1) * Math.Max(0, b.EInt) + 1);

        // Tags: damage from the shock, melt and vapour from the thermal part of the internal energy.
        double strain = Math.Max(0, b.Phi - 1);
        double thermal = b.EInt - 0.5 * k * strain * strain / rho0;
        bool shocked = b.PDev > Config.DamagePa;
        for (int s = 0; s < Block.S; s++)
        {
            if (b.Mass[s] == 0) continue;
            var mat = PlanetModel.Materials[s];
            if (shocked) b.Tag[Block.Shocked * Block.S + s] = b.Mass[s];
            if (thermal > mat.MeltJkg) b.Tag[Block.Melted * Block.S + s] = b.Mass[s];
            if (thermal > mat.VapourJkg)
            {
                b.Tag[Block.Vaporised * Block.S + s] = b.Mass[s];
                b.Tag[Block.Melted * Block.S + s] = b.Mass[s];
            }
        }

        // Shear strength: Coulomb (cohesion + friction x pressure) for solid rock, weak once damaged, none when molten or water.
        double strength = 0;
        double p = Math.Max(0, b.P);
        for (int s = 0; s < Block.S; s++)
        {
            if (b.Mass[s] == 0) continue;
            var mat = PlanetModel.Materials[s];
            long solid = b.Mass[s] - b.Tag[Block.Melted * Block.S + s];
            long damaged = Math.Min(solid, b.Tag[Block.Shocked * Block.S + s]);
            strength += (solid - damaged) * (mat.CohesionPa + mat.Friction * p);
            if (mat.Friction > 0) strength += damaged * (Config.DamagedCohesionPa + Config.DamagedFriction * p);
        }
        b.Strength = strength / total;
    }

    /// <summary>The pressure the solver sees at a face: the block's pressure moved to the face hydrostatically, less the undisturbed
    /// pressure there. Exactly zero for a block in its reference state.</summary>
    static double FacePressure(Block b, BlockFace f)
    {
        double gd = b.Gr * (f.Rf - b.Rc) + b.Gz * (f.Zf - b.Zc);
        double actual = Math.Max(0, b.P + b.Rho * gd);
        double own = Math.Max(0, b.PRef + b.RefMassKg / b.Volume * gd);
        double w = b.RefMassKg > 0 ? Math.Min(1, b.MassKg / b.RefMassKg) : 1;
        return actual - (w * own + (1 - w) * f.PRefFace);
    }

    void Flux(int k, double dt)
    {
        var f = _f[k];
        Block a = f.A, b = f.B;
        double fm, fnA, fnB, ftA, ftB, fe;
        if (a.EmptyAtStart || b.EmptyAtStart)
        {
            // A free surface: material moves into the empty block at its speed plus its pressure's release speed.
            var m = a.EmptyAtStart ? b : a;
            double sign = a.EmptyAtStart ? -1 : 1;
            double un = (f.Axis == 0 ? m.Vr : m.Vz), ut = (f.Axis == 0 ? m.Vz : m.Vr);
            double pd = FacePressure(m, f);
            double pAbs = Math.Max(0, pd + f.PRefFace);
            double outward = sign * un + pAbs / (m.Rho * m.Cs);
            double rate = outward > 0 ? m.Rho * outward : 0;
            fm = sign * rate;
            double pFace = -f.PRefFace; // zero absolute pressure, less the undisturbed pressure
            double adv = fm * un;
            fnA = a.EmptyAtStart ? adv : adv + pFace;
            fnB = b.EmptyAtStart ? adv : adv + pFace;
            ftA = ftB = fm * ut;
            double eDensity = m.Energy * BlockGrid.EnergyUnitJ / m.Volume;
            fe = fm * eDensity / m.Rho + pFace * fm / m.Rho;
        }
        else
        {
            Hllc(a, b, f, out fm, out double fn, out double ft, out fe);
            fnA = fnB = fn;
            ftA = ftB = ft;
        }

        double area = f.Area * dt;
        var donor = fm >= 0 ? a : b;
        double units = Math.Abs(fm) * area / BlockGrid.MassUnitKg;
        long donorTotal = donor.TotalMass;
        int baseIdx = k * Block.S;
        for (int s = 0; s < Block.S; s++)
        {
            long q = donorTotal > 0 && donor.Mass[s] > 0 ? (long)Math.Round(units * donor.Mass[s] / donorTotal) : 0;
            _qm[baseIdx + s] = fm >= 0 ? q : -q;
        }
        _qe[k] = (long)Math.Round(fe * area / BlockGrid.EnergyUnitJ);
        _pa[k * 2] = fnA * area; _pa[k * 2 + 1] = ftA * area;
        _pb[k * 2] = fnB * area; _pb[k * 2 + 1] = ftB * area;
    }

    static void Hllc(Block a, Block b, BlockFace f, out double fm, out double fn, out double ft, out double fe)
    {
        double rl = a.Rho, rr = b.Rho;
        double ul = f.Axis == 0 ? a.Vr : a.Vz, ur = f.Axis == 0 ? b.Vr : b.Vz;
        double tl = f.Axis == 0 ? a.Vz : a.Vr, tr = f.Axis == 0 ? b.Vz : b.Vr;
        double pl = FacePressure(a, f), pr = FacePressure(b, f);
        double el = a.Energy * BlockGrid.EnergyUnitJ / a.Volume, er = b.Energy * BlockGrid.EnergyUnitJ / b.Volume;
        double cl = a.Cs, cr = b.Cs;
        double sl = Math.Min(ul - cl, ur - cr), sr = Math.Max(ul + cl, ur + cr);
        double den = rl * (sl - ul) - rr * (sr - ur);
        double ss = den != 0 ? (pr - pl + rl * ul * (sl - ul) - rr * ur * (sr - ur)) / den : 0.5 * (ul + ur);
        if (sl >= 0)
        {
            fm = rl * ul; fn = rl * ul * ul + pl; ft = rl * ul * tl; fe = (el + pl) * ul;
            return;
        }
        if (sr <= 0)
        {
            fm = rr * ur; fn = rr * ur * ur + pr; ft = rr * ur * tr; fe = (er + pr) * ur;
            return;
        }
        if (ss >= 0)
        {
            double coef = rl * (sl - ul) / (sl - ss);
            double eStar = coef * (el / rl + (ss - ul) * (ss + pl / (rl * (sl - ul))));
            fm = rl * ul + sl * (coef - rl);
            fn = rl * ul * ul + pl + sl * (coef * ss - rl * ul);
            ft = rl * ul * tl + sl * (coef * tl - rl * tl);
            fe = (el + pl) * ul + sl * (eStar - el);
        }
        else
        {
            double coef = rr * (sr - ur) / (sr - ss);
            double eStar = coef * (er / rr + (ss - ur) * (ss + pr / (rr * (sr - ur))));
            fm = rr * ur + sr * (coef - rr);
            fn = rr * ur * ur + pr + sr * (coef * ss - rr * ur);
            ft = rr * ur * tr + sr * (coef * tr - rr * tr);
            fe = (er + pr) * ur + sr * (eStar - er);
        }
    }

    /// <summary>A block cannot send out more of a species than it holds: its outgoing face fluxes are scaled down to fit.</summary>
    void ClampOutflow(IReadOnlyList<Block> leaves)
    {
        For(leaves.Count, c =>
        {
            var b = leaves[c];
            for (int s = 0; s < Block.S; s++)
            {
                long out_ = 0;
                for (int n = _cellStart[c]; n < _cellStart[c + 1]; n++)
                {
                    int k = _cellFaces[n];
                    if (!_active[k]) continue;
                    long q = _qm[k * Block.S + s];
                    if (_f[k].A == b && q > 0) out_ += q;
                    else if (_f[k].B == b && q < 0) out_ -= q;
                }
                if (out_ <= b.Mass[s]) continue;
                for (int n = _cellStart[c]; n < _cellStart[c + 1]; n++)
                {
                    int k = _cellFaces[n];
                    if (!_active[k]) continue;
                    ref long q = ref _qm[k * Block.S + s];
                    // Only this block's outgoing faces change, so no other block writes them.
                    if (_f[k].A == b && q > 0) q = (long)((Int128)q * b.Mass[s] / out_);
                    else if (_f[k].B == b && q < 0) q = -(long)((Int128)(-q) * b.Mass[s] / out_);
                }
            }
        });
    }

    void TagFlux(int k)
    {
        var f = _f[k];
        for (int s = 0; s < Block.S; s++)
        {
            long q = _qm[k * Block.S + s];
            var donor = q >= 0 ? f.A : f.B;
            long moved = Math.Abs(q);
            for (int t = 0; t < Block.TagKinds; t++)
            {
                long tag = donor.Tag[t * Block.S + s];
                long qt = moved > 0 && tag > 0 ? (long)((Int128)moved * tag / donor.Mass[s]) : 0;
                _qt[(k * Block.TagKinds + t) * Block.S + s] = q >= 0 ? qt : -qt;
            }
        }
    }

    /// <summary>Rock strength as a shear stress limit: the impulse that slows the slip of two blocks past each other.</summary>
    void ShearImpulse(int k, double dt)
    {
        var f = _f[k];
        Block a = f.A, b = f.B;
        _jt[k] = 0;
        if (a.EmptyAtStart || b.EmptyAtStart) return;
        double strength = Math.Min(a.Strength, b.Strength);
        if (strength <= 0) return;
        double slip = f.Axis == 0 ? b.Vz - a.Vz : b.Vr - a.Vr;
        if (slip == 0) return;
        double reduced = a.MassKg * b.MassKg / (a.MassKg + b.MassKg);
        double j = Math.Min(strength * f.Area * dt, 0.25 * Math.Abs(slip) * reduced);
        _jt[k] = Math.Sign(slip) * j; // added to A's tangential momentum, taken from B's
    }

    void Apply(Block b, double dt, out long gravityWork, out long vacuum, out long radiated)
    {
        gravityWork = 0;
        vacuum = 0;
        radiated = 0;
        int c = b.Index;
        double vr0 = b.Vr, vz0 = b.Vz;
        double pr = 0, pz = 0;
        for (int n = _cellStart[c]; n < _cellStart[c + 1]; n++)
        {
            int k = _cellFaces[n];
            if (!_active[k]) continue;
            var f = _f[k];
            double sign = f.B == b ? 1 : -1;
            var mom = f.B == b ? _pb : _pa;
            for (int s = 0; s < Block.S; s++) b.Mass[s] += (long)sign * _qm[k * Block.S + s];
            for (int t = 0; t < Block.TagKinds * Block.S; t++) b.Tag[t] += (long)sign * _qt[k * Block.TagKinds * Block.S + t];
            b.Energy += (long)sign * _qe[k];
            double fn = sign * mom[k * 2], ft = sign * mom[k * 2 + 1];
            double shear = f.A == b ? _jt[k] : -_jt[k];
            if (f.Axis == 0) { pr += fn; pz += ft + shear; }
            else { pz += fn; pr += ft + shear; }
        }

        // Tags are labels on the mass: rounding may leave one a unit over its species.
        for (int t = 0; t < Block.TagKinds; t++)
            for (int s = 0; s < Block.S; s++)
                b.Tag[t * Block.S + s] = Math.Clamp(b.Tag[t * Block.S + s], 0, b.Mass[s]);

        long total = b.TotalMass;
        double kg = total * BlockGrid.MassUnitKg;
        double gr, gz;
        if (b.EmptyAtStart)
        {
            gr = kg * b.Gr;
            gz = kg * b.Gz;
        }
        else
        {
            pr += b.PDev * 2 * Math.PI * (b.R2 - b.R1) * b.Size * dt;
            double excess = kg - b.RefMassKg;
            gr = excess * (b.RefMassKg > 0 ? b.GeffR : b.Gr);
            gz = excess * (b.RefMassKg > 0 ? b.GeffZ : b.Gz);
        }
        b.MomR += pr + gr * dt;
        b.MomZ += pz + gz * dt;
        gravityWork = (long)Math.Round((gr * vr0 + gz * vz0) * dt / BlockGrid.EnergyUnitJ);
        b.Energy += gravityWork;

        if (total == 0)
        {
            vacuum = b.Energy;
            b.Energy = 0;
            b.MomR = b.MomZ = 0;
            return;
        }
        double cap = Config.SpeedCapMs * kg;
        double mom2 = b.MomR * b.MomR + b.MomZ * b.MomZ;
        if (mom2 > cap * cap)
        {
            double scale = cap / Math.Sqrt(mom2);
            b.MomR *= scale;
            b.MomZ *= scale;
            mom2 = cap * cap;
        }
        double heat = (b.Energy * BlockGrid.EnergyUnitJ - 0.5 * mom2 / kg) / kg;
        if (heat > Config.MaxHeatJkg)
        {
            radiated = (long)Math.Floor((heat - Config.MaxHeatJkg) * kg / BlockGrid.EnergyUnitJ);
            b.Energy -= radiated;
        }
    }

    // ---------------------------------------------------------------- ejecta

    void Launch(IReadOnlyList<Block> leaves)
    {
        double limit = SurfaceR + Config.BallisticAltitudeM;
        foreach (var b in leaves)
        {
            // Only blocks that are empty space in the undisturbed planet: one that holds some of the ground keeps its ejecta.
            long total = b.TotalMass;
            if (b.RefMassKg > 0 || total == 0) continue;
            double r2 = b.Zc * b.Zc + b.Rc * b.Rc;
            if (r2 < SurfaceR * SurfaceR) continue;
            double kg = total * BlockGrid.MassUnitKg;
            // Vapour moving outward with more energy per kilogram than it takes to escape leaves at once, whatever its height: the
            // plume. (Outward: the incoming impactor has that much energy too.)
            bool outward = b.MomR * b.Rc + b.MomZ * b.Zc > 0;
            bool plume = outward && b.Energy * BlockGrid.EnergyUnitJ / kg > Planet.Mu / Math.Sqrt(r2);
            // Ballistic ejecta: the whole block must be above the ballistic height, and the parcel starts from the block's lowest
            // point (the material came in through the bottom; starting from the centre of a 400 km block would give it a free
            // fall of up to 200 km it never climbed).
            double zLow = Math.Clamp(0, b.Z1, b.Z2);
            double rLow = Math.Sqrt(b.R1 * b.R1 + zLow * zLow);
            if (!plume && rLow < limit) continue;
            var p = new Parcel { Sequence = _parcelSeq++ };
            Array.Copy(b.Mass, p.Mass, Block.S);
            Array.Copy(b.Tag, p.Tag, p.Tag.Length);
            p.Energy = b.Energy;
            double vr = b.MomR / kg, vz = b.MomZ / kg;
            Array.Clear(b.Mass);
            Array.Clear(b.Tag);
            b.Energy = 0;
            b.MomR = b.MomZ = 0;
            EjectedMass += total;
            if (plume) Escape(p);
            else
            {
                double scale = rLow / Math.Sqrt(r2);
                Fly(p, b.Rc * scale, b.Zc * scale, vr, vz, kg);
            }
        }
    }

    /// <summary>Follows a parcel's Kepler path (velocity Verlet) to the original surface, or files it as escaped or orbiting.</summary>
    void Fly(Parcel p, double x, double y, double vx, double vy, double kg)
    {
        double mu = Planet.Mu, rs = SurfaceR;
        double r0 = Math.Sqrt(x * x + y * y);
        double v0 = Math.Sqrt(vx * vx + vy * vy);
        double energy = 0.5 * v0 * v0 - mu / r0;
        double h = x * vy - y * vx;
        double ecc = Math.Sqrt(Math.Max(0, 1 + 2 * energy * h * h / (mu * mu)));
        double periapsis = h * h / mu / (1 + ecc);
        if (energy >= 0)
        {
            Escape(p);
            return;
        }
        if (periapsis > rs)
        {
            for (int s = 0; s < Block.S; s++) OrbitMass[s] += p.Mass[s];
            OrbitEnergy += p.Energy;
            return;
        }
        double t0 = 0;
        double ax = -mu * x / (r0 * r0 * r0), ay = -mu * y / (r0 * r0 * r0);
        double r = r0;
        for (int i = 0; i < 2_000_000; i++)
        {
            double step = 0.002 * Math.Sqrt(r * r * r / mu);
            if (r - rs < 50_000) step = Math.Min(step, Math.Max(0.05, (r - rs) / (Math.Sqrt(vx * vx + vy * vy) + 1) * 0.5));
            double nx = x + vx * step + 0.5 * ax * step * step, ny = y + vy * step + 0.5 * ay * step * step;
            double nr = Math.Sqrt(nx * nx + ny * ny);
            double nax = -mu * nx / (nr * nr * nr), nay = -mu * ny / (nr * nr * nr);
            double nvx = vx + 0.5 * (ax + nax) * step, nvy = vy + 0.5 * (ay + nay) * step;
            if (nr <= rs)
            {
                double frac = (r - rs) / (r - nr);
                double lx = x + (nx - x) * frac, ly = y + (ny - y) * frac;
                double lvx = vx + (nvx - vx) * frac, lvy = vy + (nvy - vy) * frac;
                double speed = Math.Sqrt(2 * (energy + mu / rs));
                double scale = speed / Math.Sqrt(lvx * lvx + lvy * lvy);
                lvx *= scale; lvy *= scale;
                if (lx < 0) { lx = -lx; lvx = -lvx; } // a ring through the axis comes down on the other side
                long gain = (long)Math.Round(0.5 * kg * (speed * speed - v0 * v0) / BlockGrid.EnergyUnitJ);
                p.Energy += gain;
                GravityWork += gain;
                LandingGravityWork += gain;
                long thetaBin = (long)Math.Floor(Math.Atan2(lx, ly) / Parcel.ThetaBin);
                long timeBin = (long)Math.Floor((TimeS + t0 + step * frac) / Parcel.TimeBinS) + 1;
                if (!_parcelBins.TryGetValue((thetaBin, timeBin), out var bin))
                {
                    bin = new Parcel { Sequence = p.Sequence, LandTheta = (thetaBin + 0.5) * Parcel.ThetaBin, LandTimeS = timeBin * Parcel.TimeBinS };
                    _parcelBins.Add((thetaBin, timeBin), bin);
                    _parcels.Enqueue(bin, (bin.LandTimeS, bin.Sequence));
                }
                for (int s = 0; s < Block.S; s++) bin.Mass[s] += p.Mass[s];
                for (int t = 0; t < p.Tag.Length; t++) bin.Tag[t] += p.Tag[t];
                bin.Energy += p.Energy;
                bin.MomR += kg * lvx;
                bin.MomZ += kg * lvy;
                return;
            }
            x = nx; y = ny; vx = nvx; vy = nvy; ax = nax; ay = nay; r = nr; t0 += step;
        }
        for (int s = 0; s < Block.S; s++) OrbitMass[s] += p.Mass[s];
        OrbitEnergy += p.Energy;
    }

    void Escape(Parcel p)
    {
        for (int s = 0; s < Block.S; s++) EscapedMass[s] += p.Mass[s];
        for (int t = 0; t < p.Tag.Length; t++) EscapedTag[t] += p.Tag[t];
        EscapedEnergy += p.Energy;
    }

    void Land()
    {
        while (_parcels.Count > 0 && _parcels.Peek().LandTimeS <= TimeS)
        {
            var p = _parcels.Dequeue();
            _parcelBins.Remove(((long)Math.Floor(p.LandTheta / Parcel.ThetaBin), (long)Math.Round(p.LandTimeS / Parcel.TimeBinS)));
            // Spread over the blocks under the parcel's arc of the surface, each by the ring length it covers there.
            double rr = SurfaceR - 1;
            var blocks = new List<Block>();
            var weights = new List<long>();
            for (int k = 0; k < 16; k++)
            {
                double theta = p.LandTheta + ((k + 0.5) / 16 - 0.5) * Parcel.ThetaBin;
                var at = Grid.LeafAt(rr * Math.Abs(Math.Sin(theta)), rr * Math.Cos(theta))!;
                long w = 1 + (long)(rr * Math.Abs(Math.Sin(theta)));
                int idx = blocks.IndexOf(at);
                if (idx < 0) { blocks.Add(at); weights.Add(w); }
                else weights[idx] += w;
            }
            var part = new long[blocks.Count];
            var wts = weights.ToArray();
            for (int s = 0; s < Block.S; s++)
            {
                BlockGrid.ShareOut(p.Mass[s], wts, part, default);
                for (int k = 0; k < blocks.Count; k++) blocks[k].Mass[s] += part[k];
                for (int t = 0; t < Block.TagKinds; t++)
                {
                    BlockGrid.ShareOut(p.Tag[t * Block.S + s], wts, part, default);
                    for (int k = 0; k < blocks.Count; k++) blocks[k].Tag[t * Block.S + s] += part[k];
                }
            }
            long total = 0;
            foreach (long w in wts) total += w;
            long given = 0;
            for (int k = 0; k < blocks.Count; k++)
            {
                // The landing velocity is in the meridian plane, which is each block's own (r, z) frame.
                double share = (double)wts[k] / total;
                long e = k == blocks.Count - 1 ? p.Energy - given : (long)Math.Round(p.Energy * share);
                given += e;
                blocks[k].Energy += e;
                blocks[k].MomR += p.MomR * share;
                blocks[k].MomZ += p.MomZ * share;
                blocks[k].CalmS = 0;
                for (int s = 0; s < Block.S; s++)
                    for (int t = 0; t < Block.TagKinds; t++)
                        blocks[k].Tag[t * Block.S + s] = Math.Min(blocks[k].Tag[t * Block.S + s], blocks[k].Mass[s]);
            }
            LandedMass += p.TotalMass;
        }
    }

    // ---------------------------------------------------------------- settle, count, regrid

    /// <summary>
    /// A block that has stayed calm (it and every neighbour under <see cref="PlanetImpactConfig.CalmSpeedMs"/>) for
    /// <see cref="PlanetImpactConfig.SettleAfterS"/> settles: its present state becomes its reference, its velocity goes to zero,
    /// and its energy above the old reference moves to <see cref="Block.Settled"/>. Rock strength holds what is left.
    /// </summary>
    void Settle(IReadOnlyList<Block> leaves, bool[] touched, double dt)
    {
        int nc = leaves.Count;
        var fast = new bool[nc];
        for (int c = 0; c < nc; c++)
        {
            var b = leaves[c];
            if (!touched[c]) continue;
            long total = b.TotalMass;
            if (total == 0) continue;
            double kg = total * BlockGrid.MassUnitKg;
            double v2 = (b.MomR * b.MomR + b.MomZ * b.MomZ) / (kg * kg);
            fast[c] = v2 > Config.CalmSpeedMs * Config.CalmSpeedMs;
        }
        bool any = false;
        for (int c = 0; c < nc; c++)
        {
            var b = leaves[c];
            if (!touched[c] || b.AtReference()) continue;
            bool calm = !fast[c];
            for (int n = _cellStart[c]; n < _cellStart[c + 1] && calm; n++)
            {
                var f = _f[_cellFaces[n]];
                var other = f.A == b ? f.B : f.A;
                if (fast[other.Index]) calm = false;
            }
            b.CalmS = calm ? b.CalmS + dt : 0;
            // At least a few sound crossings of the block, so a slow wave passing through a big block is not frozen.
            double crossing = b.Cs > 0 ? b.Size / b.Cs : 0;
            if (b.CalmS < Math.Max(Config.SettleAfterS, 3 * crossing)) continue;
            Array.Copy(b.Mass, b.Ref, Block.S);
            b.Settled += b.Energy;
            b.Energy = 0;
            b.MomR = b.MomZ = 0;
            Grid.SetReference(b);
            SettledBlocks++;
            any = true;
        }
        if (any) _faces = null; // the undisturbed face pressures and gravity change with the reference
    }

    /// <summary>
    /// A block that has lost most of its undisturbed mass (under <see cref="PlanetImpactConfig.EmptiedFraction"/> of it) takes its
    /// present mass as its reference, keeping its motion and energy. The solver works with pressure and gravity relative to the
    /// reference, which only balances while a block holds about its reference mass: an emptied block would keep the buoyancy of
    /// all its missing mass and fling the little it holds upward, creating energy. With its reference reset the block sees
    /// plain pressure and gravity.
    /// </summary>
    void Rereference(IReadOnlyList<Block> leaves)
    {
        foreach (var b in leaves)
        {
            long total = b.TotalMass, reference = b.TotalRef;
            if (reference == 0 || total >= Config.EmptiedFraction * reference) continue;
            Array.Copy(b.Mass, b.Ref, Block.S);
            Grid.SetReference(b);
            Rereferenced++;
            _faces = null;
        }
    }

    void Count(IReadOnlyList<Block> leaves)
    {
        int fine = 0, activeFine = 0, activeCoarse = 0;
        foreach (var b in leaves)
        {
            bool active = !b.AtReference();
            if (b.Level > 0) fine++;
            if (active && b.Level > 0) activeFine++;
            if (active && b.Level == 0) activeCoarse++;
            if (b.Level > DeepestLevelSeen) DeepestLevelSeen = b.Level;
        }
        PeakLeaves = Math.Max(PeakLeaves, leaves.Count);
        PeakFineLeaves = Math.Max(PeakFineLeaves, fine);
        PeakActiveFine = Math.Max(PeakActiveFine, activeFine);
        PeakActiveCoarse = Math.Max(PeakActiveCoarse, activeCoarse);
        PeakParcels = Math.Max(PeakParcels, _parcels.Count);
        _lastFine = fine; _lastActiveFine = activeFine; _lastActiveCoarse = activeCoarse;
    }

    int _lastFine, _lastActiveFine, _lastActiveCoarse;

    int WantedLevel(Block b)
    {
        // The kept fine zone (RefineRadiusM) stays at the finest level, so it does not merge back while it is calm.
        if (Config.RefineRadiusM is double keep && keep > 0 && InRefineZone(b, keep)) return Config.MaxLevel;
        // Moving material, or a pressure off its undisturbed value: a shock or release wave can pass through rock that hardly moves.
        double activity = Math.Max(b.Rho * (b.Vr * b.Vr + b.Vz * b.Vz), Math.Abs(b.PDev));
        if (activity < Config.ActivityFloorPa) return 0;
        int level = 1 + (int)Math.Floor(Math.Log(activity / Config.ActivityFloorPa, 4));
        return Math.Min(level, Config.MaxLevel);
    }

    /// <summary>
    /// Splits blocks that want to be finer (their own motion or a neighbour's), and merges four siblings back when none of them
    /// wants its level and all four have settled to their reference state.
    /// </summary>
    void Regrid()
    {
        var leaves = Grid.Leaves;
        if (_faces == null) RebuildFaces();
        int nc = leaves.Count;
        var own = new int[nc];
        for (int c = 0; c < nc; c++)
        {
            var b = leaves[c];
            if (b.TotalMass == 0) continue;
            double kg = b.TotalMass * BlockGrid.MassUnitKg;
            b.Vr = b.MomR / kg;
            b.Vz = b.MomZ / kg;
            b.Rho = kg / b.Volume;
            own[c] = WantedLevel(b);
        }
        var target = new Dictionary<long, int>(nc);
        for (int c = 0; c < nc; c++)
        {
            int t = own[c];
            for (int n = _cellStart[c]; n < _cellStart[c + 1]; n++)
            {
                var f = _f[_cellFaces[n]];
                var other = f.A == leaves[c] ? f.B : f.A;
                t = Math.Max(t, own[other.Index]);
            }
            target[leaves[c].Key] = t;
        }

        bool changed = false;
        foreach (var b in new List<Block>(leaves))
        {
            if (target[b.Key] > b.Level && Grid.Leaf(b.Level, b.I, b.J) != null)
            {
                long before = Grid.Count;
                if (Grid.Split(b)) { changed = true; Splits += (Grid.Count - before) / 3; }
            }
        }

        foreach (var b in new List<Block>(Grid.Leaves))
        {
            if (b.Level == 0 || (b.I & 1) != 0 || (b.J & 1) != 0) continue;
            var kids = Grid.Children(b.Level - 1, b.I >> 1, b.J >> 1);
            if (kids == null) continue;
            bool ok = true;
            foreach (var k in kids)
                if (!target.TryGetValue(k.Key, out int t) || t >= k.Level || !k.AtReference()) { ok = false; break; }
            if (!ok || Grid.HasFinerNeighbour(kids)) continue;
            Grid.Merge(kids);
            Merges++;
            changed = true;
        }
        if (changed) _faces = null;
    }

    // ---------------------------------------------------------------- crater and reports

    /// <summary>
    /// The missing solid column along the surface: for each distance from the impact point (bins of <paramref name="binM"/>), the
    /// solid volume (everything but water) the blocks there have lost against the undisturbed planet, less what they have gained,
    /// per unit of surface area. Positive is a hole, negative is a pile. It counts mass, not the shape of a surface, so it does not
    /// jump when a block's fill crosses a threshold; a coarse block's share is spread over the arc it covers. Only blocks between
    /// <paramref name="depthM"/> under the surface and the ballistic height count; ejecta above that are in flight, not in the
    /// ground.
    /// </summary>
    public double[] MissingColumnM(double binM, int bins, double depthM = 200_000)
    {
        var missing = new double[bins];
        Span<double> kg = stackalloc double[Block.S];
        double rs = SurfaceR, top = rs + Config.BallisticAltitudeM, bottom = rs - depthM;
        foreach (var b in Grid.Leaves)
        {
            double rc = Math.Sqrt(b.Rc * b.Rc + b.Zc * b.Zc);
            if (rc < bottom || rc > top || b.Zc <= 0) continue;
            double thetaLow = Math.Atan2(b.R1, b.Z2), thetaHigh = Math.Atan2(b.R2, Math.Max(b.Z1, 1));
            double dLow = thetaLow * rs, dHigh = thetaHigh * rs;
            if (dLow >= bins * binM) continue;
            Planet.RingMasses(b.R1, b.R2, b.Z1, b.Z2, kg);
            double lost = 0;
            for (int s = 0; s < Block.S; s++)
            {
                if (s == PlanetModel.Water) continue;
                lost += (kg[s] - b.Mass[s] * BlockGrid.MassUnitKg) / PlanetModel.Materials[s].Rho0;
            }
            if (lost == 0) continue;
            // Spread over the bins under the block by surface ring area (2 pi d dd).
            int first = (int)(dLow / binM), last = Math.Min(bins - 1, (int)(dHigh / binM));
            double areaAll = dHigh * dHigh - dLow * dLow;
            for (int k = first; k <= last; k++)
            {
                double d1 = Math.Max(dLow, k * binM), d2 = Math.Min(dHigh, (k + 1) * binM);
                double share = areaAll > 0 ? (d2 * d2 - d1 * d1) / areaAll : 1;
                missing[k] += lost * share;
            }
        }
        for (int k = 0; k < bins; k++) missing[k] /= Math.PI * ((k + 1.0) * (k + 1.0) - k * k) * binM * binM;
        return missing;
    }

    /// <summary>
    /// The crater from <see cref="MissingColumnM"/>: depth is the deepest missing column near the centre, radius is where the column
    /// first stops being missing (crosses to a pile), rim is the highest pile within twice that radius, volume is the missing
    /// solid volume inside the radius.
    /// </summary>
    public CraterMeasure Crater(double maxRadiusM = 200_000)
    {
        double bin = Config.RootSizeM / (1 << Config.MaxLevel);
        int bins = (int)Math.Ceiling(maxRadiusM / bin);
        var h = MissingColumnM(bin, bins);
        int deepest = 0;
        for (int k = 1; k < bins && k * bin < 0.25 * maxRadiusM; k++)
            if (h[k] > h[deepest]) deepest = k;
        double depth = Math.Max(0, h[deepest]);
        if (depth == 0) return new CraterMeasure(0, 0, 0, 0);
        int edge = deepest;
        while (edge < bins && h[edge] > 0) edge++;
        double radius = edge * bin, volume = 0, rim = 0;
        for (int k = 0; k < edge; k++) volume += Math.Max(0, h[k]) * Math.PI * ((k + 1.0) * (k + 1.0) - k * k) * bin * bin;
        for (int k = edge; k < bins && k * bin < 2 * radius; k++) rim = Math.Max(rim, -h[k]);
        return new CraterMeasure(depth, radius, rim, volume);
    }

    void Report(double dt)
    {
        var crater = Crater();
        LastCrater = crater;
        if (crater.DepthM > MaxCrater.DepthM) MaxCraterAtS = TimeS;
        MaxCrater = new CraterMeasure(Math.Max(MaxCrater.DepthM, crater.DepthM), Math.Max(MaxCrater.RadiusM, crater.RadiusM),
            Math.Max(MaxCrater.RimM, crater.RimM), Math.Max(MaxCrater.VolumeM3, crater.VolumeM3));
        var sample = new PlanetImpactSample(Steps, TimeS, dt, Grid.Count, _lastFine, _lastActiveFine, _lastActiveCoarse, _parcels.Count, crater, WallS);
        Samples.Add(sample);
        Log?.WriteLine($"step {Steps} t {TimeS:F2} s dt {dt * 1000:F2} ms leaves {Grid.Count} fine {_lastFine} activeFine {_lastActiveFine} " +
                       $"activeCoarse {_lastActiveCoarse} parcels {_parcels.Count} crater {crater} wall {WallS:F1} s");
        Log?.Flush();
    }

    /// <summary>Runs until resolved, or a time, step or wall-clock cap.</summary>
    public string Run()
    {
        while (Step())
        {
            if (TimeS >= Config.MaxSimTimeS) return "simulated-time cap";
            if (WallS >= Config.MaxWallS) return "wall-clock cap";
            if (Steps >= Config.MaxSteps) return "step cap";
        }
        Report(0);
        return "resolved";
    }

    /// <summary>SHA-256 of the whole state: every block's integers and momentum bits, the parcels and the ledger.</summary>
    public string StateHash()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(TimeS);
        w.Write(Steps);
        foreach (var b in Grid.Leaves)
        {
            w.Write(b.Key);
            foreach (long x in b.Mass) w.Write(x);
            foreach (long x in b.Ref) w.Write(x);
            foreach (long x in b.Tag) w.Write(x);
            w.Write(b.Energy);
            w.Write(b.Settled);
            w.Write(b.MomR);
            w.Write(b.MomZ);
        }
        var parcels = new List<Parcel>(InFlight);
        parcels.Sort((x, y) => x.Sequence.CompareTo(y.Sequence));
        foreach (var p in parcels)
        {
            w.Write(p.Sequence);
            w.Write(p.LandTimeS);
            foreach (long x in p.Mass) w.Write(x);
            w.Write(p.Energy);
        }
        foreach (long x in EscapedMass) w.Write(x);
        foreach (long x in OrbitMass) w.Write(x);
        w.Write(EscapedEnergy);
        w.Write(OrbitEnergy);
        w.Write(VacuumEnergy);
        w.Write((long)(GravityWork >> 64));
        w.Write((long)GravityWork);
        w.Flush();
        return Convert.ToHexString(SHA256.HashData(ms.ToArray()));
    }
}
