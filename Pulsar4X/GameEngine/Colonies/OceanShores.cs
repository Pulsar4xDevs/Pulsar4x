using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// The dry places at the edge of a body's oceans where a colony may be founded (<see cref="ColonySites.Pick"/>). An ocean is open water that
    /// hangs together over at least <see cref="MinOceanShare"/> of the body's surface; a lake, an inland sea or a frozen sea is none.
    /// </summary>
    internal static class OceanShores
    {
        /// <summary>
        /// The least share of the body's whole surface that a sea must cover to count as an ocean. On Earth that is 5.1 million km²: twice the
        /// Mediterranean, 14 times the Caspian.
        /// </summary>
        public const double MinOceanShare = 0.01;

        /// <summary>A shore site has its ocean at most this far away, metres: the way in from the sea is looked at this often for the first dry ground.</summary>
        public const double MaxShoreDistanceM = 5_000;

        /// <summary>The seas are looked for on a grid of this many rows of latitude and twice as many columns of longitude (1 degree).</summary>
        const int Rows = 180, Columns = 2 * Rows;
        const double CellDeg = 180.0 / Rows;

        static readonly ConditionalWeakTable<BodySurface, List<RoutePoint>> s_sites = new();

        /// <summary>The shore sites in the colonies' latitude band (<see cref="ColonySites.MaxLatitudeDeg"/>), always in the same order; none on a body
        /// without an ocean there. Worked out once for each surface.</summary>
        public static IReadOnlyList<RoutePoint> Sites(BodySurface surface) => s_sites.GetValue(surface, Find);

        static List<RoutePoint> Find(BodySurface surface)
        {
            var sites = new List<RoutePoint>();
            if (surface.Params.Style != SurfaceStyle.Rocky || surface.Params.HydroExtentPercent <= 0)
                return sites;

            var kinds = Enumerable.Range(0, Rows * Columns).Select(n => KindAt(surface, Node(n))).ToArray();
            foreach (int sea in OceanNodes(kinds))
                foreach (int land in Beside(sea).Where(n => IsLand(kinds[n])))
                {
                    var site = FirstDry(surface, Node(sea), Node(land));
                    if (Math.Abs(site.LatitudeDeg) <= ColonySites.MaxLatitudeDeg)
                        sites.Add(site);
                }
            return sites;
        }

        /// <summary>The nodes of every sea that is large enough to be an ocean.</summary>
        static List<int> OceanNodes(SurfaceKind[] kinds)
        {
            // A cell's area goes by the cosine of its latitude.
            double Area(int n) => Math.Cos(Node(n).LatitudeDeg * Math.PI / 180);
            double least = MinOceanShare * Enumerable.Range(0, kinds.Length).Sum(Area);
            var oceans = new List<int>();
            var seen = new bool[kinds.Length];
            for (int first = 0; first < kinds.Length; first++)
            {
                if (seen[first] || kinds[first] != SurfaceKind.Ocean)
                    continue;
                seen[first] = true;
                var sea = new List<int> { first };
                for (int i = 0; i < sea.Count; i++)
                    foreach (int next in Beside(sea[i]))
                        if (!seen[next] && kinds[next] == SurfaceKind.Ocean)
                        {
                            seen[next] = true;
                            sea.Add(next);
                        }
                if (sea.Sum(Area) >= least)
                    oceans.AddRange(sea);
            }
            return oceans;
        }

        /// <summary>The first dry ground on the way from an ocean node to a land node, so the water it borders is that ocean's and no lake's.</summary>
        static RoutePoint FirstDry(BodySurface surface, RoutePoint sea, RoutePoint land)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(LandRoutes.DistanceKm(sea, land, surface.Params.RadiusM) * 1000 / MaxShoreDistanceM));
            for (int i = 1; i < steps; i++)
            {
                var at = LandRoutes.Between(sea, land, (double)i / steps);
                if (IsLand(KindAt(surface, at)))
                    return at;
            }
            return land;
        }

        static RoutePoint Node(int n) => new(-90 + (n / Columns + 0.5) * CellDeg, -180 + (n % Columns + 0.5) * CellDeg);

        static SurfaceKind KindAt(BodySurface surface, RoutePoint p) => surface.Sample(p.LatitudeDeg, p.LongitudeDeg).Kind;

        static bool IsLand(SurfaceKind kind) => kind is not (SurfaceKind.Ocean or SurfaceKind.SeaIce);

        /// <summary>The nodes north, south, east and west of one. Seas that only touch at a corner are two.</summary>
        static IEnumerable<int> Beside(int n)
        {
            int row = n / Columns, column = n % Columns;
            if (row > 0)
                yield return n - Columns;
            if (row < Rows - 1)
                yield return n + Columns;
            yield return row * Columns + (column + Columns - 1) % Columns;
            yield return row * Columns + (column + 1) % Columns;
        }
    }
}
