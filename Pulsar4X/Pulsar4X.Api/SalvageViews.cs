namespace Pulsar4X.Api;

/// <summary>
/// A wreck as anyone who sees it sees it (docs/plans/wrecks-salvage-spec.md): what it was, what is left in it, the crew still
/// aboard, its heat (0..1, falling to 0 as it cools) and its hull integrity (a hull at 60 % or more can be claimed with a prize
/// crew; a creature's body never can).
/// </summary>
public sealed record WreckView(
    string FormerShipName,
    string DesignName,
    int FormerOwnerId,
    DateTime DiedAt,
    double MassKg,
    double HullIntegrity,
    int IntactParts,
    int BrokenParts,
    double CargoKg,
    int CrewAboard,
    double Heat,
    bool Organic) : IComponentView
{
    /// <summary>Same value as <c>Pulsar4X.Salvage.WreckRules.ClaimHullIntegrity</c>.</summary>
    public const double ClaimHullIntegrity = 0.6;

    /// <summary>True when the hull is whole enough to claim (the claim still needs a prize crew and a ship in range).</summary>
    public bool HullClaimable => !Organic && HullIntegrity >= ClaimHullIntegrity;
}

/// <summary>Lifeboats from a wreck: the crew who left it, of faction <see cref="FactionId"/>, to be rescued or taken prisoner.</summary>
public sealed record LifeboatView(int Crew, int FactionId, string ShipName, DateTime LaunchedAt) : IComponentView;

/// <summary>A cargo crate drifting in space. Any ship with a shuttlebay can collect it; it is gone at <see cref="ExpiresAt"/>.</summary>
public sealed record CrateView(double CargoKg, DateTime ExpiresAt) : IComponentView;

/// <summary>The owner's ship's salvage job: the wreck it strips, and why it waits (empty while it works).</summary>
public sealed record SalvageJobView(int WreckId, string WreckName, string WaitReason) : IComponentView;

/// <summary>
/// Towing (docs/design/towing.md), on the viewer's ship that has a towing rig, on any hull its ship has in tow, and on that tug.
/// <see cref="TowingEntityId"/>: what it tows. <see cref="TowedByEntityId"/>: the ship towing it. <see cref="TowedMassKg"/>: what the
/// tow masses, on either end. <see cref="RatingKg"/>: the heaviest hull its working rigs hold (0 without one).
/// </summary>
public sealed record TowView(int? TowingEntityId, string TowingName, int? TowedByEntityId, string TowedByName, double TowedMassKg, double RatingKg) : IComponentView;

/// <summary>A foreign part in the owner's hold or warehouse. <see cref="Refusal"/> is why it cannot be studied, else null.</summary>
public sealed record ForeignPartRow(int ComponentId, string Name, string? Refusal);

/// <summary>
/// ADA-354: precursor ruins the viewer's crust survey found. On the body: its ruins. On the viewer's own ship: the ruins on the body it
/// orbits, with <see cref="Refusal"/> why its salvage modules cannot dig them now (null when they can, and always on the body).
/// </summary>
public sealed record ArtefactSiteView(int BodyId, string BodyName, string SiteName, int PartsLeft, double PartsMassKg, string? Refusal) : IComponentView;

/// <summary>The foreign parts the owner holds (reverse engineering, docs/plans/wrecks-salvage-spec.md item 6).</summary>
public sealed record ForeignPartsView(IReadOnlyList<ForeignPartRow> Parts) : IComponentView;
