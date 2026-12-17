namespace Pulsar4X.Api;

/// <summary>
/// A tracked doom body (the doom asteroid, or a piece of it after a split) as a faction sees it. Its chance of hitting its target
/// comes from tracking its orbit only: it is rough at first and firms up with tracking time, and it is reset by a hit or a split.
/// It is never a forecast of what a weapon will do (the splitting doom asteroid plan, decision 3).
/// </summary>
/// <param name="State">Inbound, Deflected, Split or Impacted.</param>
/// <param name="Chance">0..1, the share of its possible orbits that hit.</param>
/// <param name="Firmness">"rough", "firming" or "firm".</param>
/// <param name="SigmaKm">The spread of its predicted miss distance, km.</param>
/// <param name="EncounterDate">Its closest approach to the target (its impact date when it hits).</param>
/// <param name="Material">What a piece is made of (Stony, Rubble, Ice, Iron); "" for the original rock.</param>
/// <param name="Generation">0 for the original rock, 1 for its pieces, 2 for pieces of pieces.</param>
public sealed record DoomBodyView(
    string TargetName,
    string State,
    double Chance,
    string Firmness,
    double SigmaKm,
    DateTime EncounterDate,
    string Material,
    int Generation,
    int RootId,
    string RootName,
    double DiameterM,
    double MassKg) : IComponentView
{
    public bool IsPiece => Generation > 0;

    /// <summary>"62% (rough)", "under 0.1% (firm)".</summary>
    public string ChanceText => (Chance < 0.001 ? "under 0.1%" : Chance > 0.999 ? "over 99.9%" : Chance.ToString(Chance < 0.1 ? "P1" : "P0"))
                                + $" ({Firmness})";

    /// <summary>What tracking says so far: "hits Earth 2060-01-02", "misses Earth", or "tracking" while it is not firm.</summary>
    public string OutcomeText => State switch
    {
        "Impacted" => $"hit {TargetName} {EncounterDate:yyyy-MM-dd}",
        "Split" => "split",
        _ when Firmness != "firm" => "tracking",
        _ when Chance >= 0.5 => $"hits {TargetName} {EncounterDate:yyyy-MM-dd}",
        _ => $"misses {TargetName}",
    };
}

/// <summary>
/// The debris cloud of a split: not a threat body. It spreads at <see cref="DispersalMs"/>; its chance of hitting is the share of it
/// the target sweeps up at its passage (<see cref="EarthShare"/>), which falls as a capped meteor shower.
/// </summary>
public sealed record DebrisCloudView(
    string TargetName,
    DateTime SplitDate,
    double DispersalMs,
    double TotalMassKg,
    DateTime PassageDate,
    double EarthShare,
    int RootId,
    string RootName) : IComponentView
{
    /// <summary>The cloud's radius at <paramref name="at"/>, m.</summary>
    public double RadiusAt(DateTime at) => DispersalMs * Math.Max(0, (at - SplitDate).TotalSeconds);

    public string ShareText => EarthShare < 0.001 ? "under 0.1%" : EarthShare.ToString(EarthShare < 0.1 ? "P1" : "P0");
}

/// <summary>
/// What a crust survey found inside a doom asteroid beyond its minerals: rubble pile or monolith, and its veins, ice pockets,
/// voids and weak seams. Projected only to a faction whose crust-level survey of it is complete; its material mix is the
/// normal mineral display.
/// </summary>
public sealed record AsteroidInteriorView(string Structure, string DominantClass, IReadOnlyList<InteriorFeatureRow> Features) : IComponentView;

/// <param name="Kind">Vein, IcePocket, Void or Seam.</param>
/// <param name="SizeM">Radius (pockets, voids, a vein's thickness) or half-length (a seam).</param>
/// <param name="Strength">0..1 of the host rock.</param>
public sealed record InteriorFeatureRow(string Kind, string Material, double SizeM, double Strength);
