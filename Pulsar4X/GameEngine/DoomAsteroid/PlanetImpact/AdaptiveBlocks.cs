using System;
using System.Collections.Generic;

namespace Pulsar4X.DoomAsteroid.PlanetImpact;

/// <summary>
/// One block of the adaptive grid: a ring around the impact axis (r1..r2 out from the axis, z1..z2 along it). Masses and energy are
/// whole units (<see cref="BlockGrid.MassUnitKg"/>, <see cref="BlockGrid.EnergyUnitJ"/>), so splitting, merging and moving them
/// never creates or loses any. Momentum is a double and is not part of the ledger.
/// </summary>
public sealed class Block
{
    public const int S = PlanetModel.SpeciesCount;
    /// <summary>Tags, per species: mass that has been shocked past the damage pressure, melted, vaporised.</summary>
    public const int Shocked = 0, Melted = 1, Vaporised = 2, TagKinds = 3;

    public readonly int Level, I, J;
    public readonly long Key;
    public readonly double R1, R2, Z1, Z2, Size, Volume, Rc, Zc;

    /// <summary>Mass units per species now, and in the undisturbed planet.</summary>
    public readonly long[] Mass = new long[S], Ref = new long[S];
    /// <summary>Tag mass units, index kind * S + species; each is part of <see cref="Mass"/>.</summary>
    public readonly long[] Tag = new long[TagKinds * S];
    public double MomR, MomZ;
    /// <summary>Kinetic plus internal energy above the undisturbed planet, in energy units. May be negative.</summary>
    public long Energy;
    /// <summary>Energy units taken out of <see cref="Energy"/> when the block settled (heat left behind), see PlanetImpactSim.Settle.</summary>
    public long Settled;
    /// <summary>Simulated seconds the block and its neighbours have been calm.</summary>
    public double CalmS;

    // Reference (undisturbed) state, from the geometry and Ref.
    public double RefMassKg, PhiRef, PEq, PRef, Gr, Gz, GeffR, GeffZ;

    // Per step.
    public int Index;
    public double MassKg, Rho, Vr, Vz, P, PDev, Cs, EInt, Phi, Strength;
    public bool Quiet, EmptyAtStart;

    public Block(int level, int i, int j, double rootSize, double zMin)
    {
        Level = level; I = i; J = j;
        Key = BlockGrid.MakeKey(level, i, j);
        Size = rootSize / (1 << level);
        R1 = i * Size; R2 = R1 + Size;
        Z1 = zMin + j * Size; Z2 = Z1 + Size;
        Volume = Math.PI * (R2 * R2 - R1 * R1) * Size;
        Rc = 2.0 / 3.0 * (R2 * R2 * R2 - R1 * R1 * R1) / (R2 * R2 - R1 * R1);
        Zc = 0.5 * (Z1 + Z2);
    }

    public long TotalMass
    {
        get
        {
            long m = 0;
            for (int s = 0; s < S; s++) m += Mass[s];
            return m;
        }
    }

    public long TotalRef
    {
        get
        {
            long m = 0;
            for (int s = 0; s < S; s++) m += Ref[s];
            return m;
        }
    }

    public bool AtReference()
    {
        if (MomR != 0 || MomZ != 0 || Energy != 0) return false;
        for (int s = 0; s < S; s++)
            if (Mass[s] != Ref[s]) return false;
        return true;
    }

    public override string ToString() => $"L{Level} ({I},{J}) r {R1 / 1000:F1}-{R2 / 1000:F1} km z {Z1 / 1000:F1}-{Z2 / 1000:F1} km";
}

/// <summary>A face between two leaf blocks. A is on the low side (smaller r or z).</summary>
public sealed class BlockFace
{
    public Block A = null!;
    public Block B = null!;
    /// <summary>0: the face is normal to r; 1: normal to z.</summary>
    public int Axis;
    public double Area, Rf, Zf;
    /// <summary>Undisturbed pressure at the face.</summary>
    public double PRefFace;
}

/// <summary>
/// The adaptive quadtree of <see cref="Block"/>s over the (r, z) half plane. Root blocks are the coarse blocks; a block splits into
/// four children of half the size and four siblings merge back. Neighbouring leaves differ by at most one level. Every split and
/// merge moves whole mass and energy units, so the totals stay exact. The idea follows DamageSim3D's gas and fire blocks
/// (docs/gasfire.md there), written fresh for this axisymmetric planet.
/// </summary>
public sealed class BlockGrid
{
    public const double MassUnitKg = 1e6;
    public const double EnergyUnitJ = 1e7;

    public PlanetModel Planet { get; }
    public double RootSize { get; }
    public int RootsR { get; }
    public int RootsZ { get; }
    public int MaxLevel { get; }
    public double ZMin => -RootsZ * RootSize / 2;

    readonly Dictionary<long, Block> _leaves = new();
    List<Block>? _sorted;

    public BlockGrid(PlanetModel planet, double rootSize, int rootsR, int rootsZ, int maxLevel)
    {
        Planet = planet; RootSize = rootSize; RootsR = rootsR; RootsZ = rootsZ; MaxLevel = maxLevel;
        Span<double> kg = stackalloc double[Block.S];
        for (int i = 0; i < rootsR; i++)
        for (int j = 0; j < rootsZ; j++)
        {
            var b = new Block(0, i, j, rootSize, ZMin);
            planet.RingMasses(b.R1, b.R2, b.Z1, b.Z2, kg);
            for (int s = 0; s < Block.S; s++)
            {
                b.Ref[s] = (long)Math.Round(kg[s] / MassUnitKg);
                b.Mass[s] = b.Ref[s];
            }
            SetReference(b);
            _leaves.Add(b.Key, b);
        }
    }

    public static long MakeKey(int level, int i, int j) => ((long)level << 58) | ((long)i << 29) | (long)j;

    public int Count => _leaves.Count;

    /// <summary>The leaves in key order (level, then r, then z). Rebuilt after a split or merge.</summary>
    public IReadOnlyList<Block> Leaves
    {
        get
        {
            if (_sorted == null)
            {
                _sorted = new List<Block>(_leaves.Values);
                _sorted.Sort((x, y) => x.Key.CompareTo(y.Key));
                for (int k = 0; k < _sorted.Count; k++) _sorted[k].Index = k;
            }
            return _sorted;
        }
    }

    public Block? Leaf(int level, int i, int j) => level >= 0 && _leaves.TryGetValue(MakeKey(level, i, j), out var b) ? b : null;

    public bool InDomain(int level, int i, int j) => i >= 0 && j >= 0 && i < RootsR << level && j < RootsZ << level;

    /// <summary>The leaf holding the point, or null outside the grid.</summary>
    public Block? LeafAt(double r, double z)
    {
        if (r < 0) r = -r;
        for (int level = 0; level <= MaxLevel + 1; level++)
        {
            double size = RootSize / (1 << level);
            int i = (int)Math.Floor(r / size), j = (int)Math.Floor((z - ZMin) / size);
            if (!InDomain(level, i, j)) return null;
            var b = Leaf(level, i, j);
            if (b != null) return b;
        }
        return null;
    }

    /// <summary>The reference values that follow from the block's place and its undisturbed masses.</summary>
    public void SetReference(Block b)
    {
        double vol = 0, inverseK = 0;
        b.RefMassKg = 0;
        for (int s = 0; s < Block.S; s++)
        {
            if (b.Ref[s] == 0) continue;
            double kg = b.Ref[s] * MassUnitKg;
            var mat = PlanetModel.Materials[s];
            b.RefMassKg += kg;
            vol += kg / mat.Rho0;
            inverseK += kg / mat.Rho0 / mat.BulkPa;
        }
        b.RefMassKg = b.TotalRef * MassUnitKg; // the same sum as a block's own mass, so a block at rest matches it exactly
        b.PhiRef = vol / b.Volume;
        double rs = Math.Sqrt(b.Rc * b.Rc + b.Zc * b.Zc);
        b.PEq = Planet.PressureAt(rs);
        double k = vol > 0 ? vol / inverseK : 0;
        b.PRef = Math.Max(0, b.PEq + Math.Max(k * (b.PhiRef - 1), -b.PEq)); // the same cold pressure PlanetImpactSim uses
        double g = Planet.GravityAt(rs);
        b.Gr = rs > 0 ? -g * b.Rc / rs : 0;
        b.Gz = rs > 0 ? -g * b.Zc / rs : 0;
        b.GeffR = b.Gr;
        b.GeffZ = b.Gz;
    }

    /// <summary>
    /// Splits a leaf into four. Coarser neighbours are split first so neighbours stay within one level. Each child's undisturbed
    /// mass is the parent's shared out by the exact layer volumes; the parent's actual mass of each species follows the same
    /// shares (by volume for a species the undisturbed planet has none of there). Velocity and specific internal energy carry over.
    /// </summary>
    public bool Split(Block b)
    {
        if (b.Level >= MaxLevel || !_leaves.ContainsKey(b.Key)) return false;
        // Balance: a coarser leaf next to this one splits first.
        foreach (var (di, dj) in Directions)
        {
            var coarse = Leaf(b.Level - 1, (b.I + di) >> 1, (b.J + dj) >> 1);
            if (coarse != null && InDomain(b.Level, b.I + di, b.J + dj)) Split(coarse);
        }

        var kids = new Block[4];
        Span<double> kg = stackalloc double[Block.S];
        var refWeights = new long[4 * Block.S];
        var volumeWeights = new long[4];
        for (int c = 0; c < 4; c++)
        {
            var k = new Block(b.Level + 1, 2 * b.I + (c & 1), 2 * b.J + (c >> 1), RootSize, ZMin);
            kids[c] = k;
            Planet.RingMasses(k.R1, k.R2, k.Z1, k.Z2, kg);
            for (int s = 0; s < Block.S; s++) refWeights[c * Block.S + s] = (long)Math.Round(kg[s] / MassUnitKg);
            volumeWeights[c] = Math.Max(1, (long)Math.Round(k.Volume / 1000));
        }

        Span<long> w = stackalloc long[4];
        Span<long> part = stackalloc long[4];
        Span<long> cap = stackalloc long[4];
        for (int s = 0; s < Block.S; s++)
        {
            for (int c = 0; c < 4; c++) w[c] = refWeights[c * Block.S + s];
            if (Sum(w) == 0) volumeWeights.CopyTo(w);
            ShareOut(b.Ref[s], w, part, null);
            for (int c = 0; c < 4; c++) kids[c].Ref[s] = part[c];

            for (int c = 0; c < 4; c++) w[c] = kids[c].Ref[s];
            if (Sum(w) == 0) volumeWeights.CopyTo(w);
            ShareOut(b.Mass[s], w, part, null);
            for (int c = 0; c < 4; c++) kids[c].Mass[s] = part[c];

            for (int c = 0; c < 4; c++) { w[c] = kids[c].Mass[s]; cap[c] = kids[c].Mass[s]; }
            for (int t = 0; t < Block.TagKinds; t++)
            {
                ShareOut(b.Tag[t * Block.S + s], w, part, cap);
                for (int c = 0; c < 4; c++) kids[c].Tag[t * Block.S + s] = part[c];
            }
        }

        // Momentum: one velocity. Energy: the same kinetic and internal energy per kilogram, the remainder to the heaviest child.
        long total = b.TotalMass;
        double massKg = total * MassUnitKg;
        double vr = total > 0 ? b.MomR / massKg : 0, vz = total > 0 ? b.MomZ / massKg : 0;
        double perKg = total > 0 ? b.Energy * EnergyUnitJ / massKg : 0;
        long given = 0;
        int heaviest = 0;
        for (int c = 0; c < 4; c++)
        {
            double ckg = kids[c].TotalMass * MassUnitKg;
            kids[c].MomR = vr * ckg;
            kids[c].MomZ = vz * ckg;
            kids[c].Energy = (long)Math.Round(perKg * ckg / EnergyUnitJ);
            given += kids[c].Energy;
            if (kids[c].TotalMass > kids[heaviest].TotalMass) heaviest = c;
        }
        kids[heaviest].Energy += b.Energy - given;
        long settledGiven = 0;
        for (int c = 0; c < 4; c++)
        {
            kids[c].Settled = total > 0 ? (long)((Int128)b.Settled * kids[c].TotalMass / total) : 0;
            kids[c].CalmS = b.CalmS;
            settledGiven += kids[c].Settled;
        }
        kids[heaviest].Settled += b.Settled - settledGiven;

        _leaves.Remove(b.Key);
        foreach (var k in kids)
        {
            SetReference(k);
            _leaves.Add(k.Key, k);
        }
        _sorted = null;
        return true;
    }

    /// <summary>The four children of (level, i, j) if they are all leaves.</summary>
    public Block[]? Children(int level, int i, int j)
    {
        var kids = new Block[4];
        for (int c = 0; c < 4; c++)
        {
            var k = Leaf(level + 1, 2 * i + (c & 1), 2 * j + (c >> 1));
            if (k == null) return null;
            kids[c] = k;
        }
        return kids;
    }

    /// <summary>True when one of the children has a finer leaf beside it, so a merge would break the one-level rule.</summary>
    public bool HasFinerNeighbour(Block[] kids)
    {
        foreach (var k in kids)
        foreach (var (di, dj) in Directions)
        {
            int ni = k.I + di, nj = k.J + dj;
            if (!InDomain(k.Level, ni, nj)) continue;
            if (Leaf(k.Level, ni, nj) != null || Leaf(k.Level - 1, ni >> 1, nj >> 1) != null) continue;
            return true; // not a leaf at this level or coarser, so its children are: one level finer

        }
        return false;
    }

    /// <summary>Merges four sibling leaves into their parent: every mass, tag and energy unit is summed.</summary>
    public Block Merge(Block[] kids)
    {
        var first = kids[0];
        var p = new Block(first.Level - 1, first.I >> 1, first.J >> 1, RootSize, ZMin) { CalmS = double.MaxValue };
        foreach (var k in kids)
        {
            for (int s = 0; s < Block.S; s++) { p.Mass[s] += k.Mass[s]; p.Ref[s] += k.Ref[s]; }
            for (int t = 0; t < p.Tag.Length; t++) p.Tag[t] += k.Tag[t];
            p.MomR += k.MomR;
            p.MomZ += k.MomZ;
            p.Energy += k.Energy;
            p.Settled += k.Settled;
            p.CalmS = Math.Min(p.CalmS, k.CalmS);
            _leaves.Remove(k.Key);
        }
        SetReference(p);
        _leaves.Add(p.Key, p);
        _sorted = null;
        return p;
    }

    /// <summary>
    /// Shares <paramref name="total"/> out by whole-unit weights: each part is the floor of its exact share, and the units left go
    /// one at a time to the parts with the largest weights (lowest index on a tie) that still have room under <paramref name="cap"/>.
    /// The parts always sum to the total (given the caps can hold it).
    /// </summary>
    public static void ShareOut(long total, ReadOnlySpan<long> weights, Span<long> parts, ReadOnlySpan<long> cap)
    {
        Int128 sum = 0;
        for (int c = 0; c < weights.Length; c++) sum += weights[c];
        long given = 0;
        for (int c = 0; c < weights.Length; c++)
        {
            parts[c] = sum > 0 ? (long)((Int128)total * weights[c] / sum) : 0;
            if (cap.Length > 0 && parts[c] > cap[c]) parts[c] = cap[c];
            given += parts[c];
        }
        long left = total - given;
        // The rest goes to the largest weights first, as much as each has room for.
        Span<int> order = stackalloc int[weights.Length];
        for (int c = 0; c < order.Length; c++) order[c] = c;
        for (int x = 1; x < order.Length; x++)
            for (int y = x; y > 0 && weights[order[y]] > weights[order[y - 1]]; y--)
                (order[y], order[y - 1]) = (order[y - 1], order[y]);
        foreach (int c in order)
        {
            if (left <= 0) break;
            long take = cap.Length > 0 ? Math.Min(left, cap[c] - parts[c]) : left;
            parts[c] += take;
            left -= take;
        }
        if (left != 0) throw new InvalidOperationException("ShareOut: the caps cannot hold the total");
    }

    static long Sum(ReadOnlySpan<long> w)
    {
        long s = 0;
        foreach (long x in w) s += x;
        return s;
    }

    public static readonly (int di, int dj)[] Directions = { (1, 0), (-1, 0), (0, 1), (0, -1) };

    /// <summary>
    /// The faces between leaves, in leaf order. A face between leaves of different levels has the finer leaf's size. The axis
    /// (r = 0) has no area, and the grid's outer edges are closed: nothing gets there, since material high above the ground
    /// leaves the grid as ballistic ejecta first.
    /// </summary>
    public List<BlockFace> BuildFaces()
    {
        var leaves = Leaves;
        var faces = new List<BlockFace>(leaves.Count * 2 + 16);
        foreach (var b in leaves)
        {
            for (int axis = 0; axis < 2; axis++)
            {
                int ni = b.I + (axis == 0 ? 1 : 0), nj = b.J + (axis == 1 ? 1 : 0);
                if (!InDomain(b.Level, ni, nj)) continue;
                var same = Leaf(b.Level, ni, nj);
                if (same != null) { faces.Add(MakeFace(b, same, axis, b)); continue; }
                var coarse = Leaf(b.Level - 1, ni >> 1, nj >> 1);
                if (coarse != null) { faces.Add(MakeFace(b, coarse, axis, b)); continue; }
                for (int h = 0; h < 2; h++)
                {
                    var fine = axis == 0 ? Leaf(b.Level + 1, 2 * ni, 2 * b.J + h) : Leaf(b.Level + 1, 2 * b.I + h, 2 * nj);
                    if (fine != null) faces.Add(MakeFace(b, fine, axis, fine));
                }
            }
            for (int axis = 0; axis < 2; axis++)
            {
                // The low side: only a coarser neighbour, as this finer leaf owns that face.
                int ni = b.I - (axis == 0 ? 1 : 0), nj = b.J - (axis == 1 ? 1 : 0);
                if (!InDomain(b.Level, ni, nj) || Leaf(b.Level, ni, nj) != null) continue;
                var coarse = Leaf(b.Level - 1, ni >> 1, nj >> 1);
                if (coarse != null) faces.Add(MakeFace(coarse, b, axis, b));
            }
        }
        return faces;
    }

    static BlockFace MakeFace(Block low, Block high, int axis, Block finer)
    {
        var f = new BlockFace { A = low, B = high, Axis = axis };
        if (axis == 0)
        {
            f.Rf = finer == low ? finer.R2 : finer.R1;
            f.Zf = 0.5 * (finer.Z1 + finer.Z2);
            f.Area = 2 * Math.PI * f.Rf * finer.Size;
        }
        else
        {
            f.Zf = finer == low ? finer.Z2 : finer.Z1;
            f.Rf = 0.5 * (finer.R1 + finer.R2);
            f.Area = Math.PI * (finer.R2 * finer.R2 - finer.R1 * finer.R1);
        }
        return f;
    }
}
