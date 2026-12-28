namespace Pulsar4X.Api;

/// <summary>
/// One page of the good inspector: the ways to get a good, one hop back, and what takes it, one hop on. The Client asks for it
/// on demand; it is not pushed on the event stream. <see cref="PlaceId"/> is the colony or ship it was asked for, whose stock,
/// lines and rates the page gives; null for a page of reference only.
/// </summary>
public sealed record GoodInfoView(string GoodId, string Name, string Description)
{
    public int? PlaceId { get; init; }
    public string PlaceName { get; init; } = "";
    /// <summary>Units the place holds now.</summary>
    public long Stock { get; init; }
    /// <summary>True when the faction may not make this good yet; <see cref="UnlockedBy"/> names the tech that opens it.</summary>
    public bool Locked { get; init; }
    public string UnlockedBy { get; init; } = "";

    /// <summary>Every way to get it, the best for the place first; locked ones last.</summary>
    public IReadOnlyList<GoodSourceView> Sources { get; init; } = Array.Empty<GoodSourceView>();

    /// <summary>What takes it: recipes, then parts, then ships.</summary>
    public IReadOnlyList<GoodUseView> UsedIn { get; init; } = Array.Empty<GoodUseView>();

    /// <summary>The cargo storage type the good is kept in; null when it is not cargo.</summary>
    public GoodStorageView? StoredIn { get; init; }

    /// <summary>When the page is a storage container (a part design or template with cargo storage), what it holds; else null.</summary>
    public GoodContainerView? Container { get; init; }
}

/// <summary>A cargo storage type, e.g. "Fluid Tanks", and the containers that give it.</summary>
public sealed record GoodStorageView(string CargoTypeId, string Name)
{
    /// <summary>The container templates and the faction's container designs of this type.</summary>
    public IReadOnlyList<GoodLinkView> Containers { get; init; } = Array.Empty<GoodLinkView>();
}

/// <summary>A storage container's cargo storage type and every good kept in it.</summary>
public sealed record GoodContainerView(string CargoTypeId, string Name)
{
    public IReadOnlyList<GoodLinkView> Holds { get; init; } = Array.Empty<GoodLinkView>();
}

public enum GoodSourceKind
{
    /// <summary>A recipe or design whose product is the good.</summary>
    Recipe,
    Mining,
    Water,
    Air,
    /// <summary>A recipe that gives the good beside, or instead of, a product of its own.</summary>
    ByProduct,
    /// <summary>Spare stock at another colony of the faction.</summary>
    Colony,
    Market,
}

/// <summary>One way to get a good.</summary>
public sealed record GoodSourceView(GoodSourceKind Kind, string Name)
{
    /// <summary>The facilities that do it, e.g. "Refinery, Prefab Refinery". Empty for stock and the market.</summary>
    public string Facilities { get; init; } = "";
    /// <summary>What one batch takes. Empty for a source without a recipe.</summary>
    public IReadOnlyList<GoodLinkView> Inputs { get; init; } = Array.Empty<GoodLinkView>();
    /// <summary>What else one batch gives.</summary>
    public IReadOnlyList<GoodLinkView> AlsoGives { get; init; } = Array.Empty<GoodLinkView>();
    /// <summary>Units of the good one batch gives; 0 when there are no batches or it depends on the place.</summary>
    public long PerBatch { get; init; }
    /// <summary>Industry points one batch takes.</summary>
    public long Points { get; init; }

    /// <summary>True when the place can do this now: it has the facility and something for it to work on.</summary>
    public bool RunsHere { get; init; }
    /// <summary>Units a day at the place when <see cref="RunsHere"/>, with nothing ahead of it on the line; 0 when not known.</summary>
    public double PerDay { get; init; }
    /// <summary>The best of the ways open to the place now. At most one source has it, and none on a page without a place.</summary>
    public bool Best { get; init; }
    /// <summary>One line on where: the production line, who sells it and for how much, or what a source not running here needs.</summary>
    public string Where { get; init; } = "";

    /// <summary>The line and design for <see cref="QueueIndustryJobCommand"/>. Empty when a job cannot be queued.</summary>
    public string LineId { get; init; } = "";
    public string DesignId { get; init; } = "";
    /// <summary>The design is put up where it is built, so its job installs it (<see cref="QueueIndustryJobCommand.AutoInstall"/>).</summary>
    public bool SiteOnly { get; init; }

    /// <summary>True when the recipe, or every facility that runs it, still needs research.</summary>
    public bool Locked { get; init; }
    public string UnlockedBy { get; init; } = "";
}

/// <summary>A good in a recipe, with a page of its own.</summary>
public sealed record GoodLinkView(string GoodId, string Name, long Amount)
{
    /// <summary>Units the place holds now.</summary>
    public long Held { get; init; }
    public bool Locked { get; init; }
    public string UnlockedBy { get; init; } = "";
}

/// <summary>Something that takes the good. <see cref="GoodId"/> is its own page, empty when it has none (a colony's people).</summary>
public sealed record GoodUseView(string GoodId, string Name, string Kind, long Amount)
{
    /// <summary>Units one batch of it makes; 0 for a recipe that only gives by-products.</summary>
    public long PerBatch { get; init; }
    public bool Locked { get; init; }
    public string UnlockedBy { get; init; } = "";
}
