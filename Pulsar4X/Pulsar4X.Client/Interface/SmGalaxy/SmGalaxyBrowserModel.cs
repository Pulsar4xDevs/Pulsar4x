using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pulsar4X.Client
{
    /// <summary>
    /// One star of the lazy galaxy graph as the SM galaxy browser sees it. Procedural stars have ids 0..N-1, anchored
    /// (hand-built) systems such as Sol have negative ids. <see cref="Name"/> is the built system's name; an unbuilt star
    /// is "Star &lt;id&gt;" until a preview has shown its real name. <see cref="SystemId"/> is set once it is built.
    /// </summary>
    public sealed record SmGalaxyStar(
        int Id,
        string Name,
        bool IsBuilt,
        bool IsPending,
        bool IsAnchor,
        bool IsStartingSystem,
        IReadOnlyList<int> Links,
        string? SystemId = null,
        int TargetLinks = 0);

    /// <summary>The whole galaxy graph at one moment. <see cref="HomeId"/> is Sol (or the first starting system).</summary>
    public sealed record SmGalaxySnapshot(
        IReadOnlyList<SmGalaxyStar> Stars,
        int? HomeId,
        int MasterSeed = 0,
        string SettingsText = "");

    /// <summary>One body of a previewed system. Orbital elements, not positions, so the preview does not depend on the date.</summary>
    public sealed record SmPreviewBody(
        string Name,
        string Kind,
        string ParentName,
        double MassKg,
        double RadiusKm,
        double SemiMajorAxisAu,
        double Eccentricity,
        bool SupportsPopulations);

    /// <summary>A previewed system's jump point: which graph star it leads to and whether the far end is already built.</summary>
    public sealed record SmPreviewJumpPoint(int TargetStarId, bool Linked);

    /// <summary>
    /// A throwaway look at an unbuilt star: what building it right now would make. Plain data only; the generated
    /// system itself never leaves the detached copy it was made in.
    /// </summary>
    public sealed record SmSystemPreview(
        int StarId,
        string Name,
        string ManagerId,
        IReadOnlyList<SmPreviewBody> Stars,
        IReadOnlyList<SmPreviewBody> Bodies,
        IReadOnlyList<SmPreviewJumpPoint> JumpPoints)
    {
        /// <summary>The generated system's clock when it was made (the date the copy was taken).</summary>
        public DateTime Date { get; init; }

        /// <summary>What the system map draws: every star, body and jump point with the main map's own views.</summary>
        public IReadOnlyList<SmMapEntity> Map { get; init; } = Array.Empty<SmMapEntity>();
    }

    /// <summary>
    /// One star, body or jump point of a previewed system, carrying the same API views the main system map is drawn
    /// from. <see cref="Id"/> is the entity's id inside the throwaway copy; it only links bodies to their parents within
    /// this preview and means nothing in the live game.
    /// </summary>
    public sealed record SmMapEntity(
        int Id,
        Pulsar4X.Api.BodyKind Kind,
        string Name,
        Pulsar4X.Api.PositionView? Position,
        Pulsar4X.Api.OrbitView? Orbit,
        Pulsar4X.Api.MassVolumeView? MassVolume,
        Pulsar4X.Api.StarView? Star,
        Pulsar4X.Api.BodyView? Body)
    {
        public bool IsJumpPoint { get; init; }
        /// <summary>The graph star a jump point leads to.</summary>
        public int? JumpTargetStarId { get; init; }
        /// <summary>True when the far end is built and linked; false for a stub.</summary>
        public bool JumpLinked { get; init; }
    }

    /// <summary>
    /// What the in-process host gives the SM galaxy browser. The client library does not reference the engine, so the
    /// host (which owns the <c>Game</c>) implements this. Everything here is read-only: nothing the SM browser does may
    /// change the real game.
    /// </summary>
    public interface ISmGalaxySource
    {
        /// <summary>The current graph, or null when the game has no lazy galaxy (an older save, or no game).</summary>
        SmGalaxySnapshot? Snapshot();

        /// <summary>
        /// Starts a detached preview of an unbuilt star, generated in an isolated copy of the game that is thrown away
        /// afterwards. Returns null with <paramref name="refusal"/> set when a preview cannot be made now.
        /// </summary>
        System.Threading.Tasks.Task<SmSystemPreview>? BeginPreview(int starId, out string? refusal);
    }

    /// <summary>The state of one link, seen from the star it is listed under.</summary>
    public enum SmLinkState
    {
        /// <summary>Both ends built: a real, paired jump point.</summary>
        Linked,
        /// <summary>This end built, the far end not: this system's jump point is a stub holding the target star id.</summary>
        Stub,
        /// <summary>This end unbuilt, the far end built: the far system has a stub leading here.</summary>
        IncomingStub,
        /// <summary>Neither end built: the link exists only in the graph.</summary>
        GraphOnly,
    }

    public enum SmStarFilter
    {
        All,
        Built,
        Unbuilt,
    }

    public sealed record SmLinkRow(int OtherId, string OtherName, SmLinkState State, bool OtherIsDeadEnd, int? Distance);

    public sealed record SmStarRow(SmGalaxyStar Star, int? Distance, bool IsDeadEnd);

    public readonly record struct SmPreviewState(bool CanPreview, string Reason);

    /// <summary>
    /// Pure, ImGui-free logic behind the SM galaxy browser: jump distances (breadth-first over the whole graph, built or
    /// not), link states, dead ends, filtering and whether a star can be previewed.
    /// </summary>
    public static class SmGalaxyBrowserModel
    {
        public static Dictionary<int, SmGalaxyStar> ById(SmGalaxySnapshot snapshot)
        {
            var map = new Dictionary<int, SmGalaxyStar>(snapshot.Stars.Count);
            foreach (var star in snapshot.Stars)
                map[star.Id] = star;
            return map;
        }

        /// <summary>
        /// Jumps from <paramref name="from"/> to every star it can reach over the graph's links. Stars it cannot reach are
        /// absent. Links pointing at ids that are not in the snapshot are ignored.
        /// </summary>
        public static Dictionary<int, int> JumpDistances(SmGalaxySnapshot snapshot, int from)
        {
            var byId = ById(snapshot);
            var distances = new Dictionary<int, int>();
            if (!byId.ContainsKey(from)) return distances;
            distances[from] = 0;
            var queue = new Queue<int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                int next = distances[node] + 1;
                foreach (int other in byId[node].Links)
                {
                    if (!byId.ContainsKey(other) || distances.ContainsKey(other)) continue;
                    distances[other] = next;
                    queue.Enqueue(other);
                }
            }
            return distances;
        }

        /// <summary>A star with exactly one link: you can only leave the way you came in.</summary>
        public static bool IsDeadEnd(SmGalaxyStar star) => star.Links.Count == 1;

        public static SmLinkState LinkState(SmGalaxyStar from, SmGalaxyStar to) => (from.IsBuilt, to.IsBuilt) switch
        {
            (true, true) => SmLinkState.Linked,
            (true, false) => SmLinkState.Stub,
            (false, true) => SmLinkState.IncomingStub,
            _ => SmLinkState.GraphOnly,
        };

        public static string LinkStateLabel(SmLinkState state) => state switch
        {
            SmLinkState.Linked => "Linked",
            SmLinkState.Stub => "Stub (target unbuilt)",
            SmLinkState.IncomingStub => "Stub on the far side",
            _ => "Graph only",
        };

        /// <summary>The links of one star, in the graph's order, with the far end's state and distance.</summary>
        public static IReadOnlyList<SmLinkRow> LinkRows(SmGalaxySnapshot snapshot, int starId, IReadOnlyDictionary<int, int>? distances = null)
        {
            var byId = ById(snapshot);
            if (!byId.TryGetValue(starId, out var star)) return Array.Empty<SmLinkRow>();
            var rows = new List<SmLinkRow>(star.Links.Count);
            foreach (int otherId in star.Links)
            {
                if (!byId.TryGetValue(otherId, out var other)) continue;
                int? distance = distances != null && distances.TryGetValue(otherId, out int d) ? d : null;
                rows.Add(new SmLinkRow(otherId, other.Name, LinkState(star, other), IsDeadEnd(other), distance));
            }
            return rows;
        }

        /// <summary>
        /// The browser's list: filtered, then nearest first from the reference star (unreachable last), then by id.
        /// <paramref name="search"/> matches the name or the id.
        /// </summary>
        public static IReadOnlyList<SmStarRow> Rows(SmGalaxySnapshot snapshot, int? fromId, SmStarFilter filter = SmStarFilter.All, string? search = null)
        {
            var distances = fromId is { } from ? JumpDistances(snapshot, from) : new Dictionary<int, int>();
            string term = (search ?? "").Trim();
            return snapshot.Stars
                .Where(s => filter switch
                {
                    SmStarFilter.Built => s.IsBuilt,
                    SmStarFilter.Unbuilt => !s.IsBuilt,
                    _ => true,
                })
                .Where(s => term.Length == 0
                            || s.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || s.Id.ToString(CultureInfo.InvariantCulture) == term)
                .Select(s => new SmStarRow(s, distances.TryGetValue(s.Id, out int d) ? d : null, IsDeadEnd(s)))
                .OrderBy(r => r.Distance ?? int.MaxValue)
                .ThenBy(r => r.Star.Id)
                .ToList();
        }

        /// <summary>Whether "Preview" may be pressed for this star, and the tooltip either way.</summary>
        public static SmPreviewState PreviewState(SmGalaxyStar star)
        {
            if (star.IsBuilt) return new SmPreviewState(false, "Already built: open the system instead.");
            if (star.IsAnchor) return new SmPreviewState(false, "Anchored systems are built by game setup.");
            return new SmPreviewState(true,
                "Generate this star in a detached, throwaway copy of the game. The real game is not changed and the preview is never saved.");
        }

        public static string StateLabel(SmGalaxyStar star)
            => star.IsBuilt ? "Built" : star.IsPending ? "Queued" : "Unbuilt";

        public static string DistanceText(int? distance)
            => distance is { } d ? d.ToString(CultureInfo.InvariantCulture) : "-";

        /// <summary>Default reference star: the home (Sol) when present, else the first built star, else the first star.</summary>
        public static int? DefaultReference(SmGalaxySnapshot snapshot)
        {
            if (snapshot.HomeId is { } home && snapshot.Stars.Any(s => s.Id == home)) return home;
            return snapshot.Stars.FirstOrDefault(s => s.IsBuilt)?.Id ?? snapshot.Stars.FirstOrDefault()?.Id;
        }

        /// <summary>"12 built · 88 unbuilt · 1 queued · 16 dead ends".</summary>
        public static string Summary(SmGalaxySnapshot snapshot)
        {
            int built = snapshot.Stars.Count(s => s.IsBuilt);
            int pending = snapshot.Stars.Count(s => s.IsPending && !s.IsBuilt);
            int deadEnds = snapshot.Stars.Count(IsDeadEnd);
            return string.Format(CultureInfo.InvariantCulture, "{0} built · {1} unbuilt · {2} queued · {3} dead ends",
                built, snapshot.Stars.Count - built, pending, deadEnds);
        }

        /// <summary>Short link list for a table cell, e.g. "3 (1 stub)".</summary>
        public static string LinksText(SmGalaxySnapshot snapshot, SmGalaxyStar star)
        {
            var byId = ById(snapshot);
            int stubs = 0;
            foreach (int other in star.Links)
                if (byId.TryGetValue(other, out var o) && LinkState(star, o) == SmLinkState.Stub)
                    stubs++;
            string text = star.Links.Count.ToString(CultureInfo.InvariantCulture);
            if (stubs > 0) text += " (" + stubs.ToString(CultureInfo.InvariantCulture) + " stub" + (stubs == 1 ? ")" : "s)");
            return text;
        }
    }
}
