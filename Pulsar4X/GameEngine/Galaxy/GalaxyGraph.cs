using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Pulsar4X.Engine;

namespace Pulsar4X.Galaxy;

/// <summary>Cosmetic layout of the galaxy map. Display only: no rule reads a position.</summary>
public enum GalaxyShape
{
    Disc,
    Ring,
    Spiral,
    Elliptical,
}

/// <summary>
/// Settings for <see cref="GalaxyGraph"/>, saved with the game. The new-game screen edits them.
/// </summary>
public sealed class GalaxyGraphSettings
{
    /// <summary>The largest galaxy-size setting (the new-game screen and <see cref="GameSettings.MaxSystems"/> cap).</summary>
    public const int MaxStarCount = 1000;

    /// <summary>The generator itself accepts up to this many stars (a sanity check runs at this size).</summary>
    public const int GeneratorStarLimit = 10_000;

    /// <summary>Galaxy size: the number of procedural stars, with ids 0..StarCount-1. Anchored systems come on top.</summary>
    public int StarCount { get; set; } = 100;

    /// <summary>Cosmetic layout of the galaxy map.</summary>
    public GalaxyShape Shape { get; set; } = GalaxyShape.Disc;

    /// <summary>Fewest links (jump points) a star gets. 1 allows dead ends.</summary>
    public int MinLinks { get; set; } = 1;

    /// <summary>Most links a star gets, as far as the rules can keep to it (see determinism.md for when it is exceeded).</summary>
    public int MaxLinks { get; set; } = 6;

    /// <summary>The average a star's target link count is weighted towards (between MinLinks and MaxLinks).</summary>
    public double AverageLinks { get; set; } = 2.5;

    /// <summary>Starting systems must be at least this many jumps from each other.</summary>
    public int MinStartSeparationJumps { get; set; } = 2;

    /// <summary>Starting systems must be at most this many jumps from each other.</summary>
    public int MaxStartSeparationJumps { get; set; } = 6;

    /// <summary>Links a starting system gets into the galaxy (its attach star, then that star's neighbours).</summary>
    public int StartingSystemLinks { get; set; } = 2;

    /// <summary>How many rehashes a starting system gets before placement gives up and throws.</summary>
    public int MaxAnchorAttempts { get; set; } = 10_000;

    /// <summary>Radius of the cosmetic map. Display only.</summary>
    public double CosmeticRadius { get; set; } = 1.0;

    public GalaxyGraphSettings Clone() => (GalaxyGraphSettings)MemberwiseClone();

    /// <summary>A one-line description for save checks and logs.</summary>
    public override string ToString() => FormattableString.Invariant(
        $"stars {StarCount}, shape {Shape}, links {MinLinks}-{MaxLinks} avg {AverageLinks}, start band {MinStartSeparationJumps}-{MaxStartSeparationJumps}, start links {StartingSystemLinks}");
}

/// <summary>An anchored system (Sol, a blueprint system, a starting system) to tack onto the procedural galaxy.</summary>
/// <param name="Name">Stable name, for example "Sol" or a blueprint UniqueID. Names must be unique.</param>
/// <param name="IsStartingSystem">Starting systems are placed inside the min/max jump band from each other.</param>
/// <param name="Links">How many links it gets: one to its attach star, the rest to that star's neighbours.</param>
/// <param name="JumpsFrom">
/// Blueprint override: the anchored system this one is placed relative to (for example "system-sol"). With
/// <paramref name="Jumps"/> it skips the normal placement and the start band.
/// </param>
/// <param name="Jumps">
/// Exact jumps from <paramref name="JumpsFrom"/>. 1 links the two anchored systems directly; more attaches to a
/// procedural star exactly Jumps - 1 from it, picked by hash. An override gets that one link only.
/// </param>
public sealed record AnchorRequest(string Name, bool IsStartingSystem = false, int Links = 1, string? JumpsFrom = null, int? Jumps = null)
{
    public bool HasOverride => JumpsFrom != null && Jumps != null;
}

/// <summary>Where an anchored system was attached.</summary>
/// <param name="Id">Graph id, always negative (-1, -2, ... in sorted name order), so never a procedural star id.</param>
/// <param name="Attempt">The rehash attempt that was accepted (0 unless a starting system had to move).</param>
/// <param name="AttachStars">The procedural stars it links to; the first is the attach star. Empty for a 1-jump override.</param>
/// <param name="AnchorLinks">Other anchored systems it links to directly (a 1-jump blueprint override, either end).</param>
public sealed record AnchoredSystem(string Name, int Id, bool IsStartingSystem, int Attempt, IReadOnlyList<int> AttachStars, IReadOnlyList<int> AnchorLinks);

/// <summary>
/// The galaxy graph. Stars are ids 0..N-1 with no position in the rules. The whole graph (ints only) is a pure function
/// of the game seed and the settings, worked out once when the graph is made, so it is the same whichever star is asked
/// about first. Star systems themselves stay lazy: they are built from <see cref="SystemSeed"/> when needed. Nothing here
/// reads a runtime stream, the clock or the order of queries. See docs/design/determinism.md.
/// </summary>
public sealed class GalaxyGraph
{
    /// <summary>Bump when a rule here changes, so a save can refuse to grow an unexplored galaxy by different rules.</summary>
    public const int GeneratorVersion = 2;

    static readonly ulong StarDomain = SeedTree.Hash("star");

    readonly ulong _root;
    readonly int[] _parent;        // spanning-tree parent, -1 for the tree's root
    readonly int[] _target;        // each star's target link count k_i
    readonly ReadOnlyCollection<int>[] _links; // procedural links, ascending
    readonly Dictionary<int, List<int>> _anchorsAt = new();
    readonly List<AnchoredSystem> _anchors = new();

    public GalaxyGraphSettings Settings { get; }
    public int MasterSeed { get; }
    public int StarCount { get; }
    public IReadOnlyList<AnchoredSystem> Anchors => _anchors;

    /// <summary>The star the spanning tree grows from (the first in the shuffled tree order).</summary>
    public int TreeRoot { get; }

    public GalaxyGraph(int masterSeed, GalaxyGraphSettings settings, IEnumerable<AnchorRequest>? anchors = null)
    {
        if (settings.StarCount < 1 || settings.StarCount > GalaxyGraphSettings.GeneratorStarLimit)
            throw new ArgumentOutOfRangeException(nameof(settings), $"StarCount must be 1..{GalaxyGraphSettings.GeneratorStarLimit}.");
        if (settings.MinLinks < 1 || settings.MaxLinks < settings.MinLinks)
            throw new ArgumentOutOfRangeException(nameof(settings), "Links must satisfy 1 <= MinLinks <= MaxLinks.");
        if (settings.AverageLinks < settings.MinLinks || settings.AverageLinks > settings.MaxLinks)
            throw new ArgumentOutOfRangeException(nameof(settings), "AverageLinks must be between MinLinks and MaxLinks.");
        if (settings.MinStartSeparationJumps < 0 || settings.MaxStartSeparationJumps < settings.MinStartSeparationJumps)
            throw new ArgumentOutOfRangeException(nameof(settings), "Start separation band must satisfy 0 <= min <= max.");

        Settings = settings.Clone();
        MasterSeed = masterSeed;
        StarCount = settings.StarCount;
        _root = SeedTree.Root(masterSeed);

        int n = StarCount;
        _target = new int[n];
        for (int i = 0; i < n; i++)
            _target[i] = DrawTarget(i);

        var adjacency = new List<int>[n];
        for (int i = 0; i < n; i++) adjacency[i] = new List<int>();
        _parent = BuildTree(adjacency, out int treeRoot);
        TreeRoot = treeRoot;
        AddExtraLinks(adjacency);

        _links = new ReadOnlyCollection<int>[n];
        for (int i = 0; i < n; i++)
        {
            adjacency[i].Sort();
            _links[i] = adjacency[i].AsReadOnly();
        }

        PlaceAnchors(anchors ?? Array.Empty<AnchorRequest>());
    }

    /// <summary>
    /// Star i's target link count: MinLinks plus a binomial draw over (MaxLinks - MinLinks) trials, each with chance
    /// (AverageLinks - MinLinks) / (MaxLinks - MinLinks). Its mean is exactly AverageLinks and it peaks near it.
    /// </summary>
    int DrawTarget(int star)
    {
        int span = Settings.MaxLinks - Settings.MinLinks;
        if (span == 0) return Settings.MinLinks;
        double chance = (Settings.AverageLinks - Settings.MinLinks) / span;
        var rng = new Pcg32Random(SeedTree.Derive(_root, "link-target", star));
        int k = Settings.MinLinks;
        for (int t = 0; t < span; t++)
            if (rng.NextDouble() < chance) k++;
        return k;
    }

    /// <summary>
    /// The spanning tree. Stars join in a shuffled order (a permutation from the seed, so no id is favoured); each joins
    /// one star that joined earlier, picked by hash among those with room under their own target, then under MaxLinks,
    /// and as a last resort the earlier star with the fewest tree links. Every star then reaches the tree's root.
    /// </summary>
    int[] BuildTree(List<int>[] adjacency, out int treeRoot)
    {
        int n = StarCount;
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        var shuffle = new Pcg32Random(SeedTree.Derive(_root, "tree-order", 0));
        for (int i = n - 1; i > 0; i--)
        {
            int j = shuffle.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        var parent = new int[n];
        parent[order[0]] = -1;
        treeRoot = order[0];
        for (int t = 1; t < n; t++)
        {
            int star = order[t];
            var picks = new Pcg32Random(SeedTree.Derive(_root, "parent", star));
            int chosen = -1;
            for (int attempt = 0; attempt < 32 && chosen < 0; attempt++)
            {
                int candidate = order[picks.Next(t)];
                int cap = attempt < 16 ? _target[candidate] : Settings.MaxLinks;
                if (adjacency[candidate].Count < cap) chosen = candidate;
            }
            if (chosen < 0)
            {
                chosen = order[0];
                for (int u = 1; u < t; u++)
                    if (adjacency[order[u]].Count < adjacency[chosen].Count) chosen = order[u];
            }
            parent[star] = chosen;
            adjacency[star].Add(chosen);
            adjacency[chosen].Add(star);
        }
        return parent;
    }

    /// <summary>
    /// Tops every star up to its target. Stars go in id order; each picks partners by hash among stars still under their
    /// own target, then under MaxLinks, and as a last resort any star, so a star never ends below its target (and so
    /// never below MinLinks) when the galaxy has enough stars. A link is two-way, so a partner counts it too.
    /// </summary>
    void AddExtraLinks(List<int>[] adjacency)
    {
        int n = StarCount;
        for (int star = 0; star < n; star++)
        {
            int need = Math.Min(_target[star], n - 1) - adjacency[star].Count;
            if (need <= 0) continue;
            var picks = new Pcg32Random(SeedTree.Derive(_root, "link", star));
            for (int pass = 0; pass < 3 && need > 0; pass++)
            {
                int attempts = 8 * need + 16;
                for (int a = 0; a < attempts && need > 0; a++)
                {
                    int candidate = picks.Next(n);
                    if (candidate == star || adjacency[star].Contains(candidate)) continue;
                    int count = adjacency[candidate].Count;
                    bool room = pass switch { 0 => count < _target[candidate], 1 => count < Settings.MaxLinks, _ => true };
                    if (!room) continue;
                    adjacency[star].Add(candidate);
                    adjacency[candidate].Add(star);
                    need--;
                }
            }
            // Very small galaxies: walk the ids so the target is still met.
            for (int candidate = 0; candidate < n && need > 0; candidate++)
            {
                if (candidate == star || adjacency[star].Contains(candidate)) continue;
                adjacency[star].Add(candidate);
                adjacency[candidate].Add(star);
                need--;
            }
        }
    }

    /// <summary>A procedural star's system seed: the root of everything built inside that system.</summary>
    public ulong SystemSeed(int star)
    {
        CheckStar(star);
        return SeedTree.Derive(_root, StarDomain, star);
    }

    /// <summary>The star's spanning-tree parent, or -1 for <see cref="TreeRoot"/>.</summary>
    public int Parent(int star)
    {
        CheckStar(star);
        return _parent[star];
    }

    /// <summary>The star's target link count k_i, drawn from its seed. Its real count is at least this.</summary>
    public int TargetLinks(int star)
    {
        CheckStar(star);
        return _target[star];
    }

    /// <summary>
    /// Every link of a graph id, one jump point each: procedural links (ids >= 0, ascending), then anchored systems
    /// attached to it (negative ids, -1 first). For an anchored id, its attach stars.
    /// </summary>
    public IReadOnlyList<int> LinksOf(int id)
    {
        if (id < 0)
        {
            var anchor = AnchorById(id);
            return anchor.AnchorLinks.Count == 0 ? anchor.AttachStars : anchor.AttachStars.Concat(anchor.AnchorLinks).ToList().AsReadOnly();
        }
        var procedural = ProceduralLinksOf(id);
        if (!_anchorsAt.TryGetValue(id, out var anchored)) return procedural;
        return procedural.Concat(anchored.OrderByDescending(x => x)).ToList().AsReadOnly();
    }

    /// <summary>The procedural links of a star (no anchored systems).</summary>
    public IReadOnlyList<int> ProceduralLinksOf(int star)
    {
        CheckStar(star);
        return _links[star];
    }

    /// <summary>Whether two graph ids (procedural or anchored) are linked.</summary>
    public bool AreLinked(int a, int b) => a != b && LinksOf(a).Contains(b);

    /// <summary>Whether a graph id is a procedural star or a placed anchored system.</summary>
    public bool Contains(int id) => id >= 0 ? id < StarCount : -id - 1 < _anchors.Count;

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

    /// <summary>
    /// A cosmetic map position for a star, in the galaxy's <see cref="GalaxyGraphSettings.Shape"/>, derived from the
    /// star's seed. Display only: nothing in the rules may use it.
    /// </summary>
    public (double X, double Y) CosmeticPosition(int star)
    {
        var rng = new Pcg32Random(SeedTree.Derive(SystemSeed(star), "position", 0));
        double u = rng.NextDouble(), v = rng.NextDouble(), w = rng.NextDouble();
        double radius = Settings.CosmeticRadius;
        double r, theta;
        switch (Settings.Shape)
        {
            case GalaxyShape.Ring:
                r = radius * (0.7 + 0.3 * u);
                theta = 2 * Math.PI * v;
                break;
            case GalaxyShape.Spiral:
                // Two arms; stars scatter a little off the arm.
                r = radius * Math.Sqrt(u);
                theta = 3 * Math.PI * r / radius + (v < 0.5 ? 0 : Math.PI) + (w - 0.5) * 0.6;
                break;
            case GalaxyShape.Elliptical:
                r = radius * Math.Sqrt(u);
                theta = 2 * Math.PI * v;
                return (r * Math.Cos(theta), 0.5 * r * Math.Sin(theta));
            default:
                r = radius * Math.Sqrt(u);
                theta = 2 * Math.PI * v;
                break;
        }
        return (r * Math.Cos(theta), r * Math.Sin(theta));
    }

    public AnchoredSystem Anchor(string name) => _anchors.First(a => a.Name == name);

    public AnchoredSystem AnchorById(int id)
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
        // Sorted name order, so the same names give the same placement whatever order they were requested in. Ids are
        // the sorted index, overrides included.
        var sorted = requests.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
        for (int k = 1; k < sorted.Count; k++)
            if (sorted[k].Name == sorted[k - 1].Name)
                throw new ArgumentException($"Anchored system name used twice: {sorted[k].Name}.");
        var placed = new AnchoredSystem?[sorted.Count];
        var anchorLinks = new List<int>[sorted.Count];
        for (int k = 0; k < sorted.Count; k++) anchorLinks[k] = new List<int>();

        // First the normal rules, then the blueprint overrides (which may sit next to a system placed by them).
        var placedStarts = new List<IReadOnlyList<int>>();
        for (int index = 0; index < sorted.Count; index++)
        {
            var request = sorted[index];
            if (request.Links < 1) throw new ArgumentException($"{request.Name} needs at least one link.");
            if (request.HasOverride) continue;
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
            Record(placed, index, new AnchoredSystem(request.Name, id, request.IsStartingSystem, attempt, attach, anchorLinks[index]));
            if (request.IsStartingSystem) placedStarts.Add(attach);
        }

        // Overrides in sorted order, each once the system it counts from is placed (so a chain of overrides works).
        bool progress = true;
        while (progress)
        {
            progress = false;
            for (int index = 0; index < sorted.Count; index++)
            {
                var request = sorted[index];
                if (placed[index] != null || !request.HasOverride) continue;
                int from = sorted.FindIndex(r => r.Name == request.JumpsFrom);
                if (from < 0)
                    throw new ArgumentException($"{request.Name} is placed {request.Jumps} jumps from {request.JumpsFrom}, which is not in the galaxy.");
                if (placed[from] == null) continue;
                if (request.Jumps < 1) throw new ArgumentException($"{request.Name}: Jumps must be at least 1.");

                int id = -(index + 1), fromId = -(from + 1);
                IReadOnlyList<int> attach;
                if (request.Jumps == 1)
                {
                    attach = Array.Empty<int>();
                    anchorLinks[index].Add(fromId);
                    anchorLinks[from].Add(id);
                }
                else
                {
                    attach = new[] { StarAtExactJumps(request, fromId, request.Jumps!.Value - 1) };
                }
                Record(placed, index, new AnchoredSystem(request.Name, id, request.IsStartingSystem, 0, attach, anchorLinks[index]));
                progress = true;
            }
        }
        for (int index = 0; index < sorted.Count; index++)
            if (placed[index] == null)
                throw new ArgumentException($"{sorted[index].Name}: its JumpsFrom chain never reaches a placed system (a loop?).");
    }

    void Record(AnchoredSystem?[] placed, int index, AnchoredSystem anchor)
    {
        placed[index] = anchor;
        // Visible to LinksOf (and so to later override searches) straight away.
        while (_anchors.Count <= index) _anchors.Add(null!);
        _anchors[index] = anchor;
        foreach (int star in anchor.AttachStars)
        {
            if (!_anchorsAt.TryGetValue(star, out var list)) _anchorsAt[star] = list = new List<int>();
            list.Add(anchor.Id);
        }
    }

    /// <summary>
    /// A procedural star exactly <paramref name="jumps"/> from graph id <paramref name="fromId"/> over the whole graph,
    /// picked by Derive(root, "anchor", name:0) among those stars in id order.
    /// </summary>
    int StarAtExactJumps(AnchorRequest request, int fromId, int jumps)
    {
        var stars = StarsAtExactJumps(fromId, jumps);
        if (stars.Count == 0)
            throw new InvalidOperationException($"No star is exactly {jumps} jumps from {request.JumpsFrom} for {request.Name}; the galaxy is too small.");
        ulong node0 = SeedTree.Derive(_root, "anchor", request.Name + ":0");
        return stars[(int)(node0 % (ulong)stars.Count)];
    }

    /// <summary>
    /// The procedural stars exactly <paramref name="jumps"/> from graph id <paramref name="fromId"/> over the whole graph
    /// (anchored systems included as steps), in id order. Empty when the galaxy has none that far.
    /// </summary>
    public IReadOnlyList<int> StarsAtExactJumps(int fromId, int jumps)
    {
        var seen = new HashSet<int> { fromId };
        var frontier = new List<int> { fromId };
        for (int depth = 1; depth <= jumps && frontier.Count > 0; depth++)
        {
            var next = new List<int>();
            foreach (int node in frontier)
                foreach (int n in LinksOf(node))
                    if (seen.Add(n)) next.Add(n);
            frontier = next;
        }
        return frontier.Where(n => n >= 0).OrderBy(n => n).ToList();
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
