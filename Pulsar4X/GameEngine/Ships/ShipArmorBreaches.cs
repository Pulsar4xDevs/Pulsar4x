using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships
{
    /// <summary>
    /// Maps a ship's armour plate health to the outline segments the map draws as holes. The plates are the ones
    /// <see cref="ShipSceneBuilder"/> lays along the armour outline: slot id "armor.&lt;edge&gt;" for an edge, or
    /// "armor.&lt;edge&gt;.&lt;piece&gt;" for a slanted edge cut into pieces. This reproduces that numbering exactly, so a plate id
    /// reported by a damage engine (or persisted on the ship) lands on the stretch of outline it lines.
    /// </summary>
    public static class ShipArmorBreaches
    {
        /// <summary>One armour plate: its slot id and the stretch of the armour outline it lines (ship frame metres, in outline order).</summary>
        public readonly record struct Plate(string Id, double X0, double Y0, double X1, double Y1);

        /// <summary>
        /// Every plate of an outline, in the order and with the ids <see cref="ShipSceneBuilder"/> gives them. An edge beside an open bay
        /// door (<paramref name="doors"/>) has plates only on the stretches either side of it (<see cref="BayDoorSpans.Stretches"/>).
        /// </summary>
        public static List<Plate> Plates(Polygon2 outline, IReadOnlyList<BayDoorSpan> doors)
        {
            var plates = new List<Plate>();
            var v = outline.Vertices;
            for (int i = 0; i < v.Count; i++)
            {
                var p = v[i];
                var q = v[(i + 1) % v.Count];
                double ex = q.X - p.X, ey = q.Y - p.Y;
                double length = Math.Sqrt(ex * ex + ey * ey);
                if (!(length > 0))
                    continue;
                bool slanted = ex != 0 && !ShipSceneBuilder.Straight(p.Y, q.Y);
                var pieces = new List<(double From, double To)>();
                foreach (var (from, to) in BayDoorSpans.Stretches(p, q, doors))
                {
                    int n = slanted ? Math.Clamp((int)Math.Ceiling((to - from) * length / ShipSceneBuilder.SlantPieceM), 1, ShipSceneBuilder.MaxSlantPieces) : 1;
                    for (int k = 0; k < n; k++)
                        pieces.Add((from + (to - from) * k / n, from + (to - from) * (k + 1) / n));
                }
                for (int k = 0; k < pieces.Count; k++)
                {
                    var (t0, t1) = pieces[k];
                    string id = pieces.Count > 1 ? $"{ShipSceneBuilder.ArmorPrefix}{i}.{k}" : $"{ShipSceneBuilder.ArmorPrefix}{i}";
                    plates.Add(new Plate(id, p.X + ex * t0, p.Y + ey * t0, p.X + ex * t1, p.Y + ey * t1));
                }
            }
            return plates;
        }

        /// <summary>
        /// The damaged plates (health below 1) as outline segments, in outline order; null when none are damaged (an intact ship
        /// allocates nothing). A plate absent from <paramref name="armorPlateHealth"/> is intact; health is clamped to 0..1 and a
        /// non-finite value counts as intact.
        /// </summary>
        public static ArmorBreachSegment[]? Of(Polygon2? outline, IReadOnlyList<BayDoorSpan> doors, IReadOnlyDictionary<string, float>? armorPlateHealth)
        {
            if (outline == null || armorPlateHealth == null || armorPlateHealth.Count == 0)
                return null;
            List<ArmorBreachSegment>? hit = null;
            foreach (var plate in Plates(outline, doors))
            {
                if (!armorPlateHealth.TryGetValue(plate.Id, out float health) || !float.IsFinite(health) || health >= 1f)
                    continue;
                (hit ??= new List<ArmorBreachSegment>()).Add(new ArmorBreachSegment(plate.X0, plate.Y0, plate.X1, plate.Y1, Math.Clamp(health, 0f, 1f)));
            }
            return hit?.ToArray();
        }
    }
}
