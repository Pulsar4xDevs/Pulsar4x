using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Pulsar4X.Engine;

namespace Pulsar4X.Galaxy;

/// <summary>
/// Settings for <see cref="GalaxyGraph"/>. Plain options for now; the new-game screen wires them up in a later phase.
/// </summary>
public sealed class GalaxyGraphSettings
{
    /// <summary>The largest galaxy-size setting the generator supports (and is performance-tested at).</summary>
    public const int MaxStarCount = 10_000;

    /// <summary>Galaxy size: the number of procedural stars, with ids 0..StarCount-1.</summary>
    public int StarCount { get; set; } = 1000;

    /// <summary>
    /// Link density: the average number of extra links per star on top of the spanning tree (which alone gives an
    /// average of just under two). 0 is a pure tree (every route is a chokepoint); 2-3 is a well-connected web.
    /// Because there is one jump point at each end of each link, this is also the jump-point density.
    /// </summary>
    public double ExtraLinksPerStar { get; set; } = 1.0;

    /// <summary>Starting systems must be at least this many jumps from each other.</summary>
    public int MinStartSeparationJumps { get; set; } = 3;

    /// <summary>Starting systems must be at most this many jumps from each other.</summary>
    public int MaxStartSeparationJumps { get; set; } = 8;

    /// <summary>How many rehashes a starting system gets before placement gives up and throws.</summary>
    public int MaxAnchorAttempts { get; set; } = 10_000;

    /// <summary>Radius of the disc cosmetic positions are drawn in. Display only.</summary>
    public double CosmeticRadius { get; set; } = 1.0;
}

/// <summary>An anchored system (Sol, a blueprint system, a starting system) to tack onto the procedural galaxy.</summary>
/// <param name="Name">Stable name, for example "Sol" or a blueprint UniqueID. Names must be unique.</param>
/// <param name="IsStartingSystem">Starting systems are placed inside the min/max jump band from each other.</param>
/// <param name="Links">How many links it gets: one to its attach star, the rest to that star's neighbours.</param>
public sealed record AnchorRequest(string Name, bool IsStartingSystem = false, int Links = 1);

/// <summary>Where an anchored system was attached.</summary>
/// <param name="Id">Graph id, always negative (-1, -2, ... in sorted name order), so never a procedural star id.</param>
/// <param name="Attempt">The rehash attempt that was accepted (0 unless a starting system had to move).</param>
/// <param name="AttachStars">The procedural stars it links to; the first is the attach star.</param>
public sealed record AnchoredSystem(string Name, int Id, bool IsStartingSystem, int Attempt, IReadOnlyList<int> AttachStars);

/// <summary>
/// The lazy, positionless galaxy graph. Stars are ids 0..N-1; whether two stars are linked is a pure function of the
/// game seed and the pair, so a star's links are the same whichever star is asked about first. Nothing here reads
/// a runtime stream, the clock or the order of queries. See docs/design/determinism.md.
/// </summary>
public sealed class GalaxyGraph
{
    /// <summary>Bump when a rule here changes, so a save can refuse to grow an unexplored galaxy by different rules.</summary>
    public const int GeneratorVersion = 1;

    static readonly ulong StarDomain = SeedTree.Hash("star");
    static readonly ulong ParentDomain = SeedTree.Hash("parent");
    static readonly ulong LinkDomain = SeedTree.Hash("link");

    readonly ulong _root;
    readonly ulong _linkThreshold; // a pair is an extra link when its hash is below this
    readonly bool _anyExtraLinks;
    readonly int[] _parent;        // _parent[i] = p(i), -1 for star 0; O(N) ints, computed up front
    readonly object _lock = new();
    readonly Dictionary<int, ReadOnlyCollection<int>> _proceduralLinks = new();
    readonly Dictionary<int, List<int>> _anchorsAt = new();
    readonly List<AnchoredSystem> _anchors = new();

    public GalaxyGraphSettings Settings { get; }
    public int MasterSeed { get; }
    public int StarCount { get; }
    public IReadOnlyList<AnchoredSystem> Anchors => _anchors;

    public GalaxyGraph(int masterSeed, GalaxyGraphSettings settings, IEnumerable<AnchorRequest>? anchors = null)
    {
        if (settings.StarCount < 1 || settings.StarCount > GalaxyGraphSettings.MaxStarCount)
            throw new ArgumentOutOfRangeException(nameof(settings), $"StarCount must be 1..{GalaxyGraphSettings.MaxStarCount}.");
        if (settings.ExtraLinksPerStar < 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "ExtraLinksPerStar cannot be negative.");
        if (settings.MinStartSeparationJumps < 0 || settings.MaxStartSeparationJumps < settings.MinStartSeparationJumps)
            throw new ArgumentOutOfRangeException(nameof(settings), "Start separation band must satisfy 0 <= min <= max.");

        Settings = settings;
        MasterSeed = masterSeed;
        StarCount = settings.StarCount;
        _root = SeedTree.Root(masterSeed);

        // Probability that a given pair is an extra link, so each star expects ExtraLinksPerStar of them.
        double p = StarCount > 1 ? Math.Min(1.0, settings.ExtraLinksPerStar / (StarCount - 1)) : 0.0;
        _anyExtraLinks = p > 0;
        _linkThreshold = p >= 1.0 ? ulong.MaxValue : (ulong)(p * 18446744073709551616.0);

        _parent = new int[StarCount];
        _parent[0] = -1;
        for (int i = 1; i < StarCount; i++)
            _parent[i] = (int)(SeedTree.Derive(_root, ParentDomain, i) % (ulong)i);

        PlaceAnchors(anchors ?? Array.Empty<AnchorRequest>());
    }

    /// <summary>A procedural star's system seed: the root of everything built inside that system.</summary>
    public ulong SystemSeed(int star)
    {
        CheckStar(star);
        return SeedTree.Derive(_root, StarDomain, star);
    }

    /// <summary>The star's spanning-tree parent p(i) = Derive(root, "parent", i) mod i, or -1 for star 0.</summary>
    public int Parent(int star)
    {
        CheckStar(star);
        return _parent[star];
    }

    /// <summary>Whether two procedural stars are linked (tree link or extra link; a pair counts once).</summary>
    public bool AreProcedurallyLinked(int a, int b)
    {
        CheckStar(a);
        CheckStar(b);
        if (a == b) return false;
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        return _parent[hi] == lo || IsExtraLink(lo, hi);
    }

    bool IsExtraLink(int lo, int hi)
        => _anyExtraLinks && SeedTree.Derive(_root, LinkDomain, ((long)lo << 32) | (uint)hi) < _linkThreshold;

    /// <summary>
    /// Every link of a star, sorted by id: procedural links first (ids >= 0 ascending), then anchored systems
    /// attached to it (negative ids). Works for an anchored id too. One jump point per entry.
    /// </summary>
    public IReadOnlyList<int> LinksOf(int id)
    {
        if (id < 0) return AnchorById(id).AttachStars;
        var procedural = ProceduralLinksOf(id);
        List<int>? anchored;
        lock (_lock)
            _anchorsAt.TryGetValue(id, out anchored);
        if (anchored == null) return procedural;
        return procedural.Concat(anchored.OrderByDescending(x => x)).ToList().AsReadOnly();
    }

    /// <summary>The procedural links of a star (no anchored systems). O(N) hashes the first time, then cached.</summary>
    public IReadOnlyList<int> ProceduralLinksOf(int star)
    {
        CheckStar(star);
        lock (_lock)
        {
            if (_proceduralLinks.TryGetValue(star, out var cached)) return cached;
        }
        var list = new List<int>();
        for (int j = 0; j < StarCount; j++)
        {
            if (j == star) continue;
            int lo = Math.Min(star, j), hi = Math.Max(star, j);
            if (_parent[hi] == lo || IsExtraLink(lo, hi))
                list.Add(j);
        }
        var result = list.AsReadOnly();
        lock (_lock)
            _proceduralLinks[star] = result;
        return result;
    }

    /// <summary>Whether two graph ids (procedural or anchored) are linked.</summary>
    public bool AreLinked(int a, int b) => a != b && LinksOf(a).Contains(b);

    /// <summary>
    /// The seed of the jump point in <paramref name="id"/>'s system that leads to <paramref name="other"/>:
    /// Derive(systemNode, "jump-point", other). Building one system never needs the other end built.
    /// </summary>
    public ulong JumpPointSeed(int id, int other)
    {
        if (!AreLinked(id, other))
            throw new ArgumentException($"{id} and {other} are not linked.");
        ulong systemNode = id >= 0 ? SystemSeed(id) : SeedTree.Derive(_root, "anchored-system", AnchorById(id).Name);
        return SeedTree.Derive(systemNode, "jump-point", other);
    }

    /// <summary>A cosmetic map position in a disc, derived from the star's seed. Nothing in the logic may use it.</summary>
    public (double X, double Y) CosmeticPosition(int star)
    {
        var rng = new Pcg32Random(SeedTree.Derive(SystemSeed(star), "position", 0));
        double r = Settings.CosmeticRadius * Math.Sqrt(rng.NextDouble());
        double theta = 2 * Math.PI * rng.NextDouble();
        return (r * Math.Cos(theta), r * Math.Sin(theta));
    }

    public AnchoredSystem Anchor(string name) => _anchors.First(a => a.Name == name);

    AnchoredSystem AnchorById(int id)
    {
        int index = -id - 1;
        if (index < 0 || index >= _anchors.Count) throw new ArgumentOutOfRangeException(nameof(id));
        return _anchors[index];
    }

    /// <summary>
    /// Jumps between two graph ids over the whole graph, or null if more than <paramref name="maxJumps"/>.
    /// Bounded breadth-first search.
    /// </summary>
    public int? JumpsBetween(int from, int to, int maxJumps)
    {
        if (from == to) return 0;
        var seen = new HashSet<int> { from };
        var frontier = new List<int> { from };
        for (int depth = 1; depth <= maxJumps && frontier.Count > 0; depth++)
        {
            var next = new List<int>();
            foreach (int node in frontier)
                foreach (int n in LinksOf(node))
                {
                    if (n == to) return depth;
                    if (seen.Add(n)) next.Add(n);
                }
            frontier = next;
        }
        return null;
    }

    void CheckStar(int star)
    {
        if (star < 0 || star >= StarCount) throw new ArgumentOutOfRangeException(nameof(star), $"Not a procedural star: {star}.");
    }

    // ---- anchored systems ----

    void PlaceAnchors(IEnumerable<AnchorRequest> requests)
    {
        // Sorted name order, so the same names give the same placement whatever order they were requested in.
        var sorted = requests.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
        for (int k = 1; k < sorted.Count; k++)
            if (sorted[k].Name == sorted[k - 1].Name)
                throw new ArgumentException($"Anchored system name used twice: {sorted[k].Name}.");

        var placedStarts = new List<IReadOnlyList<int>>();
        for (int index = 0; index < sorted.Count; index++)
        {
            var request = sorted[index];
            if (request.Links < 1) throw new ArgumentException($"{request.Name} needs at least one link.");
            int maxAttempts = request.IsStartingSystem ? Settings.MaxAnchorAttempts : 1;
            IReadOnlyList<int>? attach = null;
            int attempt = 0;
            for (; attempt < maxAttempts; attempt++)
            {
                var candidate = AttachSet(request, attempt);
                if (!request.IsStartingSystem || placedStarts.All(other => InBand(candidate, other)))
                {
                    attach = candidate;
                    break;
                }
            }
            if (attach == null)
                throw new InvalidOperationException(
                    $"Could not place starting system {request.Name} {Settings.MinStartSeparationJumps}-{Settings.MaxStartSeparationJumps} jumps from the others in {maxAttempts} attempts.");

            int id = -(index + 1);
            _anchors.Add(new AnchoredSystem(request.Name, id, request.IsStartingSystem, attempt, attach));
            if (request.IsStartingSystem) placedStarts.Add(attach);
            foreach (int star in attach)
            {
                if (!_anchorsAt.TryGetValue(star, out var list)) _anchorsAt[star] = list = new List<int>();
                list.Add(id);
            }
        }
    }

    /// <summary>
    /// Candidate attach stars for an anchored system: Derive(root, "anchor", name:attempt) mod N picks the attach star;
    /// extra links go to that star's procedural neighbours, ranked by a hash of the candidate and the neighbour.
    /// </summary>
    IReadOnlyList<int> AttachSet(AnchorRequest request, int attempt)
    {
        ulong node = SeedTree.Derive(_root, "anchor", request.Name + ":" + attempt);
        int attachStar = (int)(node % (ulong)StarCount);
        var set = new List<int> { attachStar };
        if (request.Links > 1)
            set.AddRange(ProceduralLinksOf(attachStar)
                .OrderBy(n => SeedTree.Derive(node, "anchor-link", n))
                .ThenBy(n => n)
                .Take(request.Links - 1));
        return set.AsReadOnly();
    }

    /// <summary>
    /// Whether two starting systems with these attach sets would be inside the jump band. A path between them is one
    /// jump out to an attach star, the procedural distance between the nearest attach stars, and one jump in. Going
    /// through another anchored system is never shorter (its attach stars are all within one jump of each other).
    /// </summary>
    bool InBand(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        int jumps = 2 + (ProceduralDistance(a, b, Settings.MaxStartSeparationJumps - 2) ?? int.MaxValue / 2);
        return jumps >= Settings.MinStartSeparationJumps && jumps <= Settings.MaxStartSeparationJumps;
    }

    /// <summary>Fewest procedural jumps from any star in <paramref name="from"/> to any in <paramref name="to"/>, up to max.</summary>
    int? ProceduralDistance(IReadOnlyList<int> from, IReadOnlyList<int> to, int max)
    {
        if (max < 0) return null;
        var targets = new HashSet<int>(to);
        var seen = new HashSet<int>(from);
        if (seen.Overlaps(targets)) return 0;
        var frontier = new List<int>(from);
        for (int depth = 1; depth <= max && frontier.Count > 0; depth++)
        {
            var next = new List<int>();
            foreach (int node in frontier)
                foreach (int n in ProceduralLinksOf(node))
                {
                    if (targets.Contains(n)) return depth;
                    if (seen.Add(n)) next.Add(n);
                }
            frontier = next;
        }
        return null;
    }
}
