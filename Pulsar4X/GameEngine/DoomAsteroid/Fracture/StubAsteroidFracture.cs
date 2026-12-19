using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;
using Ds3d = DamageSim3D.Core.Bodies;

namespace Pulsar4X.DoomAsteroid.Fracture;

/// <summary>
/// Stand-in for DamageSim3D's fracture (plan section 4) until it is vendored (phase 9). It keeps DamageSim3D's coupling: the hit goes
/// through <c>AsteroidHit.Resolve</c> unchanged, on the rock as <see cref="DoomAsteroidDamage.BodyOf"/> builds it, for the coupled
/// energy, the mass lost and the speed change. Then section 3's rules, ignoring where the features are:
/// <list type="bullet">
/// <item>Q = coupled energy / mass; below Q*D,eff (<see cref="AsteroidInteriorGenerator.EffectiveQStarD"/>) it craters, and the mass
/// lost is the debris;</item>
/// <item>at or above it splits: the largest piece takes f_L = clamp(0.5 − 0.5 (Q/Q*D,eff − 1), floor, 0.5) of the mass (halved into
/// two along a weak seam), the rest is drawn from the power law N(&gt;D) ∝ D^exponent; each drawn piece's material is drawn by the
/// interior's mass shares;</item>
/// <item>pieces move off at v_disp = min(cap, v_esc √(Q/Q*D,eff)) × 0.5–1.5, smaller ones faster (up to 3×), in random directions in
/// the orbital plane; the largest piece balances their momentum; pieces slower than escape fall back onto the largest;</item>
/// <item>pieces under their class cut-off, and all but the <see cref="SplitOptions.MaxFragments"/> heaviest, go to the debris cloud.</item>
/// </list>
/// Deterministic from <see cref="AsteroidSplitInput.Seed"/>; fragment mass + debris mass = input mass.
/// </summary>
public sealed class StubAsteroidFracture : IAsteroidFracture
{
    /// <summary>Draws from the power law stop here; whatever is left goes to the debris cloud.</summary>
    public const int MaxDraws = 1_000_000;

    /// <summary>Density of a piece of ice or iron, kg/m³ (stone and rubble keep the parent's bulk density).</summary>
    public const double IceKgM3 = 1000, IronKgM3 = 7800;

    public AsteroidSplitResult Split(AsteroidSplitInput input)
    {
        var o = input.Options;
        var body = input.Body;
        var interior = input.Interior;
        double mass = body.MassKg, radius = body.RadiusM;
        double bulk = body.BulkDensityKgM3 > 0 ? body.BulkDensityKgM3 : mass / (4.0 / 3.0 * Math.PI * radius * radius * radius);
        double qStar = AsteroidInteriorGenerator.EffectiveQStarD(o, interior);

        var spec = new Ds3d.BodySpec(radius, bulk, DoomAsteroidDamage.Porosity, DoomAsteroidDamage.CohesionPa, Ds3d.BodyStructure.RubblePile)
        {
            CatastrophicDisruptionJPerKg = qStar,
        };
        var hit = Ds3d.AsteroidHit.Resolve(spec, HitOf(input.Impulse));
        var dir = Unit(input.Impulse.DirX, input.Impulse.DirY, input.Impulse.DirZ);
        var result = new AsteroidSplitResult
        {
            CoupledEnergyJ = hit.CoupledEnergyJ,
            QJKg = mass > 0 ? hit.CoupledEnergyJ / mass : 0,
            QStarEffJKg = qStar,
            DeltaVX = dir.X * hit.DeltaVMagnitudeMs,
            DeltaVY = dir.Y * hit.DeltaVMagnitudeMs,
            DeltaVZ = dir.Z * hit.DeltaVMagnitudeMs,
        };
        var shares = Shares(interior);
        double escape = Math.Sqrt(2 * 6.674e-11 * mass / radius);

        if (mass <= 0 || result.QJKg < qStar)
        {
            double lost = Math.Clamp(hit.MassLostKg, 0, mass);
            result.Outcome = SplitOutcome.Cratered;
            result.LargestFragmentFraction = mass > 0 ? 1 - lost / mass : 0;
            result.Debris = new DebrisCloud { TotalMassKg = lost, Fractions = shares.ToArray(), MeanDispersalMS = escape };
            result.MeanDispersalMS = escape;
            return result;
        }

        var rng = new Pcg32Random(unchecked((ulong)(uint)input.Seed));
        double ratio = result.QJKg / qStar;
        double largestShare = Math.Clamp(0.5 - 0.5 * (ratio - 1), o.LargestPieceFloor, 0.5);
        double dispersal = Math.Min(o.DispersalCapMS, escape * Math.Sqrt(ratio));
        bool seam = interior.Features.Any(f => f.Kind == FeatureKind.Seam && f.Strength < 1);
        var host = shares.OrderByDescending(s => s.Fraction).First().Material;

        // The largest piece, or two halves of it along a weak seam.
        var pieces = new List<Piece>();
        if (seam)
        {
            pieces.Add(new Piece(largestShare / 2 * mass, host, true));
            pieces.Add(new Piece(largestShare / 2 * mass, host, true));
        }
        else
            pieces.Add(new Piece(largestShare * mass, host, true));

        // The rest from the power law, between the smallest cut-off and the largest piece. The share of the mass in pieces
        // smaller than the smallest cut-off is dust, straight to the cloud.
        var debris = new Dictionary<InteriorMaterial, double>();
        double budget = mass - pieces.Sum(p => p.MassKg);
        double q = o.PowerLawExponent;
        double dMin = Math.Min(o.CutoffIronM, Math.Min(o.CutoffStonyM, o.CutoffIcyM));
        double dMax = Diameter(pieces[0].MassKg, bulk);
        if (dMax > dMin && q < 0 && q > -3)
        {
            double dust = budget * Math.Pow(dMin / dMax, q + 3);
            AddByShares(debris, shares, dust);
            budget -= dust;
            double lo = Math.Pow(dMin, q), hi = Math.Pow(dMax, q);
            int draws = 0;
            while (budget > 0 && draws++ < MaxDraws)
            {
                double d = Math.Pow(lo - rng.NextDouble() * (lo - hi), 1 / q);
                var material = Pick(shares, rng.NextDouble());
                double m = Math.Min(budget, Math.PI / 6 * d * d * d * Density(material, bulk));
                pieces.Add(new Piece(m, material, false));
                budget -= m;
            }
        }
        AddByShares(debris, shares, Math.Max(0, budget));

        // The largest piece keeps the parent's interior; the others heaviest first.
        var largest = pieces[0];
        pieces.Sort((a, b) => b.MassKg.CompareTo(a.MassKg));
        var kept = new List<Piece> { largest };
        foreach (var p in pieces)
        {
            if (p == largest)
                continue;
            if (Diameter(p.MassKg, Density(p.Material, bulk)) < AsteroidInteriorGenerator.CutoffDiameterM(o, p.Material))
            {
                Add(debris, p.Material, p.MassKg);
                continue;
            }
            // Smaller pieces faster: 1× for the largest's size up to 3×.
            double size = Math.Clamp(Math.Pow(Diameter(largest.MassKg, bulk) / Diameter(p.MassKg, Density(p.Material, bulk)), 0.25), 1, 3);
            p.Speed = dispersal * (0.5 + rng.NextDouble()) * size;
            p.Angle = 2 * Math.PI * rng.NextDouble();
            p.At = 0.9 * radius * Math.Sqrt(rng.NextDouble());
            p.AtAngle = 2 * Math.PI * rng.NextDouble();
            if (o.ReaccumulateBelowEscape && p.Speed < escape && !p.Largest)
            {
                largest.MassKg += p.MassKg;
                continue;
            }
            kept.Add(p);
        }
        // Over the per-split cap: the lightest go to the cloud.
        kept = kept.OrderByDescending(p => p.MassKg).ToList();
        foreach (var p in kept.Skip(Math.Max(1, o.MaxFragments)))
            Add(debris, p.Material, p.MassKg);
        kept = kept.Take(Math.Max(1, o.MaxFragments)).ToList();

        // The largest piece (the first, after the merges) balances the others' momentum.
        var main = kept[0];
        double px = 0, py = 0;
        foreach (var p in kept.Skip(1))
        {
            px += p.MassKg * p.Speed * Math.Cos(p.Angle);
            py += p.MassKg * p.Speed * Math.Sin(p.Angle);
        }
        var fragments = new List<Fragment>();
        foreach (var p in kept)
        {
            double density = p.Largest ? bulk : Density(p.Material, bulk);
            double vx = p == main ? -px / p.MassKg : p.Speed * Math.Cos(p.Angle);
            double vy = p == main ? -py / p.MassKg : p.Speed * Math.Sin(p.Angle);
            double r = Math.Cbrt(3 * p.MassKg / (4 * Math.PI * density));
            fragments.Add(new Fragment
            {
                MassKg = p.MassKg,
                RadiusM = r,
                Material = p.Material,
                X = p.At * Math.Cos(p.AtAngle),
                Y = p.At * Math.Sin(p.AtAngle),
                VX = vx + result.DeltaVX,
                VY = vy + result.DeltaVY,
                VZ = result.DeltaVZ,
                Interior = p.Largest ? Inherit(interior, r) : Single(p.Material),
            });
        }

        double fragmentMass = fragments.Sum(f => f.MassKg);
        double debrisMass = Math.Max(0, mass - fragmentMass);
        double debrisTotal = debris.Values.Sum();
        result.Outcome = SplitOutcome.Split;
        result.Fragments = fragments.ToArray();
        result.LargestFragmentFraction = fragments.Max(f => f.MassKg) / mass;
        result.MeanDispersalMS = dispersal;
        result.Debris = new DebrisCloud
        {
            TotalMassKg = debrisMass,
            Fractions = debrisTotal > 0
                ? debris.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).Select(kv => new MaterialFraction(kv.Key, kv.Value / debrisTotal)).ToArray()
                : shares.ToArray(),
            // The small stuff flies fastest.
            MeanDispersalMS = Math.Min(o.DispersalCapMS, 2 * dispersal),
        };
        return result;
    }

    sealed class Piece
    {
        public double MassKg;
        public readonly InteriorMaterial Material;
        public readonly bool Largest;
        public double Speed, Angle, At, AtAngle;

        public Piece(double massKg, InteriorMaterial material, bool largest)
        {
            MassKg = massKg;
            Material = material;
            Largest = largest;
        }
    }

    /// <summary>The impulse as DamageSim3D's hit: a kinetic impactor (steel; a filler as a contact burst), or a nuclear burst at its
    /// stand-off, at contact, or buried.</summary>
    static Ds3d.BodyHitSpec HitOf(ImpulseSpec i)
    {
        if (i.Kind == ImpulseKind.Kinetic)
        {
            var kinetic = Ds3d.BodyHitSpec.Kinetic(Math.Max(i.ImpactorMassKg, 1e-9), Math.Max(i.ImpactorSpeedMS, 1e-9), DoomAsteroidDamage.SteelKgM3);
            return i.YieldJ > 0 ? kinetic with { ExplosiveYieldJ = i.YieldJ } : kinetic;
        }
        var nuclear = Ds3d.BodyHitSpec.Nuclear(i.YieldJ / 4.184e12, Math.Max(0, i.BurstDistanceM));
        return i.BurstDistanceM < 0 ? nuclear with { BurstDepthM = -i.BurstDistanceM } : nuclear;
    }

    /// <summary>The interior's materials with mass (voids hold none), shares summing to 1; all stone when it has none.</summary>
    static List<MaterialFraction> Shares(AsteroidInterior interior)
    {
        var solid = interior.Fractions.Where(f => f.Material != InteriorMaterial.Void && f.Fraction > 0).ToList();
        double total = solid.Sum(f => f.Fraction);
        if (total <= 0)
            return new List<MaterialFraction> { new(InteriorMaterial.Stony, 1) };
        return solid.Select(f => new MaterialFraction(f.Material, f.Fraction / total)).ToList();
    }

    static InteriorMaterial Pick(List<MaterialFraction> shares, double u)
    {
        foreach (var s in shares)
        {
            if (u < s.Fraction)
                return s.Material;
            u -= s.Fraction;
        }
        return shares[^1].Material;
    }

    static void AddByShares(Dictionary<InteriorMaterial, double> debris, List<MaterialFraction> shares, double massKg)
    {
        foreach (var s in shares)
            Add(debris, s.Material, massKg * s.Fraction);
    }

    static void Add(Dictionary<InteriorMaterial, double> debris, InteriorMaterial material, double massKg)
        => debris[material] = (debris.TryGetValue(material, out double m) ? m : 0) + massKg;

    static double Density(InteriorMaterial material, double bulk) => material switch
    {
        InteriorMaterial.Ice => IceKgM3,
        InteriorMaterial.Iron => IronKgM3,
        _ => bulk,
    };

    static double Diameter(double massKg, double density) => Math.Cbrt(6 * massKg / (Math.PI * density));

    static (double X, double Y, double Z) Unit(double x, double y, double z)
    {
        double l = Math.Sqrt(x * x + y * y + z * z);
        return l > 0 ? (x / l, y / l, z / l) : (1, 0, 0);
    }

    /// <summary>The largest piece keeps the parent's mix and the features that lie inside its own radius.</summary>
    static AsteroidInterior Inherit(AsteroidInterior parent, double radiusM) => new()
    {
        Structure = parent.Structure,
        DominantClass = parent.DominantClass,
        Fractions = parent.Fractions.ToArray(),
        Features = parent.Features.Where(f => Math.Sqrt(f.X * f.X + f.Y * f.Y + f.Z * f.Z) < radiusM).ToArray(),
    };

    /// <summary>A smaller piece is a monolith of one material.</summary>
    static AsteroidInterior Single(InteriorMaterial material) => new()
    {
        Structure = BodyStructure.Monolith,
        DominantClass = AsteroidInteriorGenerator.ClassOf(material),
        Fractions = new[] { new MaterialFraction(material, 1) },
    };
}
