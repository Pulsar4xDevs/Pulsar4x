using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid.Fracture;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// What a doom asteroid (or one of its pieces) is made of inside: the mass share of each material, rubble pile or monolith,
/// and its veins, ice pockets, voids and weak seams. Rolled by Pulsar at game start from <c>asteroidInterior.json</c>
/// (<see cref="AsteroidInteriorGenerator"/>); a piece inherits its interior from the fracture (<see cref="Fragment.Interior"/>).
/// The survey reads the materials as minerals (<see cref="AsteroidInteriorGenerator.MineralsOf"/>); the fracture takes it as
/// input (<see cref="ToSplitInterior"/>).
/// </summary>
public class AsteroidInteriorDB : BaseDataBlob
{
    /// <summary>The seed it was rolled from: the game seed and the body id.</summary>
    [JsonProperty] public int Seed { get; internal set; }
    [JsonProperty] public BodyStructure Structure { get; internal set; }
    /// <summary>Stony, Ice or Iron: picks the cut-off, Q*D and the airburst behaviour.</summary>
    [JsonProperty] public InteriorMaterial DominantClass { get; internal set; }
    [JsonProperty] public List<MaterialFraction> Fractions { get; internal set; } = new();
    [JsonProperty] public List<InteriorFeature> Features { get; internal set; } = new();

    public AsteroidInteriorDB() { }

    public AsteroidInteriorDB(AsteroidInteriorDB other)
    {
        Seed = other.Seed;
        Structure = other.Structure;
        DominantClass = other.DominantClass;
        Fractions = new List<MaterialFraction>(other.Fractions);
        Features = other.Features.Select(Copy).ToList();
    }

    /// <summary>From the fracture's interior of a piece.</summary>
    public static AsteroidInteriorDB From(AsteroidInterior interior, int seed) => new()
    {
        Seed = seed,
        Structure = interior.Structure,
        DominantClass = interior.DominantClass,
        Fractions = interior.Fractions.ToList(),
        Features = interior.Features.Select(Copy).ToList(),
    };

    /// <summary>The share of <paramref name="material"/>, 0 when it has none.</summary>
    public double ShareOf(InteriorMaterial material) => Fractions.Where(f => f.Material == material).Sum(f => f.Fraction);

    /// <summary>As the fracture takes it (<see cref="AsteroidSplitInput.Interior"/>).</summary>
    public AsteroidInterior ToSplitInterior() => new()
    {
        Structure = Structure,
        DominantClass = DominantClass,
        Fractions = Fractions.ToArray(),
        Features = Features.Select(Copy).ToArray(),
    };

    static InteriorFeature Copy(InteriorFeature f) => new()
    {
        Kind = f.Kind, Material = f.Material, X = f.X, Y = f.Y, Z = f.Z, SizeM = f.SizeM, DirX = f.DirX, DirY = f.DirY, DirZ = f.DirZ,
        Strength = f.Strength,
    };

    public override object Clone() => new AsteroidInteriorDB(this);
}
