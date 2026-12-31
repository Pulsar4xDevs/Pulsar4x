using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>One known system on the galaxy map.</summary>
    internal sealed record GalaxyMapNode(
        string SystemId,
        string Name,
        double X,
        double Y,
        bool HasPosition,
        int OwnColonies,
        IReadOnlyList<string> KnownLinks,
        int UnexploredJumpPoints);

    /// <summary>A jump link between two known systems. <see cref="A"/> sorts before <see cref="B"/>.</summary>
    internal sealed record GalaxyMapLink(string A, string B);

    /// <summary>A short line out of a known system for a jump point whose far side we do not know. Angle in radians.</summary>
    internal sealed record GalaxyMapStub(string SystemId, double Angle);

    internal sealed record GalaxyMapLayout(
        IReadOnlyList<GalaxyMapNode> Nodes,
        IReadOnlyList<GalaxyMapLink> Links,
        IReadOnlyList<GalaxyMapStub> Stubs);

    /// <summary>
    /// How the map is looked at: the world point at the middle of the view and pixels per graph unit. Screen y grows
    /// down, world y grows up.
    /// </summary>
    internal readonly record struct GalaxyMapView(double CentreX, double CentreY, double Scale);

    /// <summary>
    /// The galaxy map's data, built only from what the faction's client already holds: its known systems and the jump
    /// points projected into them. A link is drawn when a jump point in a known system names a known destination; a
    /// jump point with no destination (or one we do not list) becomes a stub, so an unexplored system's name, id and
    /// place never reach the map. Pure: no ImGui, no game.
    /// </summary>
    internal static class GalaxyMapModel
    {
        public const double MinScale = 5;
        public const double MaxScale = 20000;

        public static GalaxyMapLayout Build(IEnumerable<SystemSummary> known, Func<string, IEnumerable<EntitySnapshot>?> entitiesOf)
        {
            var systems = known.ToList();
            var knownIds = new HashSet<string>(systems.Select(s => s.SystemId));

            // Systems with no graph position (a game made without a galaxy graph) go on a ring around the rest.
            double extent = 0;
            foreach (var s in systems)
                if (s.GalaxyX is { } x && s.GalaxyY is { } y)
                    extent = Math.Max(extent, Math.Sqrt(x * x + y * y));
            double ringRadius = extent > 0 ? extent * 1.2 : 1;
            var unplaced = systems.Where(s => s.GalaxyX == null || s.GalaxyY == null).Select(s => s.SystemId).ToList();

            var nodes = new List<GalaxyMapNode>(systems.Count);
            var links = new HashSet<GalaxyMapLink>();
            var stubs = new List<GalaxyMapStub>();
            foreach (var s in systems)
            {
                int colonies = 0;
                var linked = new SortedSet<string>(StringComparer.Ordinal);
                int unexplored = 0;
                foreach (var e in entitiesOf(s.SystemId) ?? Enumerable.Empty<EntitySnapshot>())
                {
                    if (e.Kind == BodyKind.Colony && e.Relation == OwnerRelation.Owned)
                        colonies++;
                    if (e.GetView<JumpPointView>() is not { } jump)
                        continue;
                    if (jump.DestinationSystemId is { } to && knownIds.Contains(to) && to != s.SystemId)
                    {
                        linked.Add(to);
                        links.Add(string.CompareOrdinal(s.SystemId, to) < 0 ? new GalaxyMapLink(s.SystemId, to) : new GalaxyMapLink(to, s.SystemId));
                    }
                    else
                        unexplored++;
                }

                double nx, ny;
                bool placed = s.GalaxyX != null && s.GalaxyY != null;
                if (placed)
                {
                    nx = s.GalaxyX!.Value;
                    ny = s.GalaxyY!.Value;
                }
                else
                {
                    double a = 2 * Math.PI * unplaced.IndexOf(s.SystemId) / unplaced.Count;
                    nx = ringRadius * Math.Cos(a);
                    ny = ringRadius * Math.Sin(a);
                }
                nodes.Add(new GalaxyMapNode(s.SystemId, s.Name, nx, ny, placed, colonies, linked.ToList(), unexplored));

                // Evenly round the system, starting straight up; the angle says nothing about where the far side is.
                for (int i = 0; i < unexplored; i++)
                    stubs.Add(new GalaxyMapStub(s.SystemId, Math.PI / 2 + 2 * Math.PI * i / unexplored));
            }

            var orderedLinks = links.OrderBy(l => l.A, StringComparer.Ordinal).ThenBy(l => l.B, StringComparer.Ordinal).ToList();
            return new GalaxyMapLayout(nodes, orderedLinks, stubs);
        }

        /// <summary>The view that fits every node into <paramref name="width"/> x <paramref name="height"/> pixels with a margin.</summary>
        public static GalaxyMapView Fit(IReadOnlyList<GalaxyMapNode> nodes, double width, double height, double marginPx = 40)
        {
            if (nodes.Count == 0)
                return new GalaxyMapView(0, 0, 200);
            double minX = nodes.Min(n => n.X), maxX = nodes.Max(n => n.X);
            double minY = nodes.Min(n => n.Y), maxY = nodes.Max(n => n.Y);
            double spanX = maxX - minX, spanY = maxY - minY;
            double usableW = Math.Max(1, width - 2 * marginPx), usableH = Math.Max(1, height - 2 * marginPx);
            double scale;
            if (spanX <= 0 && spanY <= 0)
                scale = 200;
            else
                scale = Math.Min(spanX > 0 ? usableW / spanX : double.MaxValue, spanY > 0 ? usableH / spanY : double.MaxValue);
            return new GalaxyMapView((minX + maxX) / 2, (minY + maxY) / 2, Math.Clamp(scale, MinScale, MaxScale));
        }

        /// <summary>A world point in pixels from the view's top-left corner.</summary>
        public static (double X, double Y) ToScreen(GalaxyMapView view, double width, double height, double x, double y)
            => (width / 2 + (x - view.CentreX) * view.Scale, height / 2 - (y - view.CentreY) * view.Scale);

        public static (double X, double Y) ToWorld(GalaxyMapView view, double width, double height, double sx, double sy)
            => (view.CentreX + (sx - width / 2) / view.Scale, view.CentreY - (sy - height / 2) / view.Scale);

        /// <summary>Moves the view by a mouse drag of (<paramref name="dx"/>, <paramref name="dy"/>) pixels.</summary>
        public static GalaxyMapView Pan(GalaxyMapView view, double dx, double dy)
            => view with { CentreX = view.CentreX - dx / view.Scale, CentreY = view.CentreY + dy / view.Scale };

        /// <summary>Zooms by <paramref name="factor"/>, keeping the world point under the mouse where it is.</summary>
        public static GalaxyMapView ZoomAt(GalaxyMapView view, double width, double height, double factor, double sx, double sy)
        {
            var (wx, wy) = ToWorld(view, width, height, sx, sy);
            double scale = Math.Clamp(view.Scale * factor, MinScale, MaxScale);
            return new GalaxyMapView(wx - (sx - width / 2) / scale, wy + (sy - height / 2) / scale, scale);
        }

        /// <summary>The system drawn nearest the mouse, within <paramref name="radiusPx"/> pixels, if any.</summary>
        public static string? HitTest(IReadOnlyList<GalaxyMapNode> nodes, GalaxyMapView view, double width, double height,
            double sx, double sy, double radiusPx)
        {
            string? best = null;
            double bestSq = radiusPx * radiusPx;
            foreach (var n in nodes)
            {
                var (px, py) = ToScreen(view, width, height, n.X, n.Y);
                double dx = px - sx, dy = py - sy, d = dx * dx + dy * dy;
                if (d <= bestSq)
                {
                    bestSq = d;
                    best = n.SystemId;
                }
            }
            return best;
        }

        /// <summary>The hover text for a system.</summary>
        public static string Describe(GalaxyMapNode node, IReadOnlyDictionary<string, string> namesById)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            var lines = new List<string> { node.Name };
            lines.Add(node.OwnColonies == 0 ? "No colonies of ours" : node.OwnColonies.ToString(c) + (node.OwnColonies == 1 ? " colony of ours" : " colonies of ours"));
            lines.Add(node.KnownLinks.Count == 0
                ? "No known links"
                : "Links to " + string.Join(", ", node.KnownLinks.Select(id => namesById.TryGetValue(id, out var n) ? n : id)));
            if (node.UnexploredJumpPoints > 0)
                lines.Add(node.UnexploredJumpPoints.ToString(c) + (node.UnexploredJumpPoints == 1 ? " unexplored jump point" : " unexplored jump points"));
            if (!node.HasPosition)
                lines.Add("No galaxy position: placed on the outer ring");
            return string.Join("\n", lines);
        }
    }
}
