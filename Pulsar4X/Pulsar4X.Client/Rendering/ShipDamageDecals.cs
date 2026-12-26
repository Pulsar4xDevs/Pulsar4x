using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A damage mark on a hull: the tile it is drawn with, its middle in the hull's flat frame (<see cref="ShipHullFrame"/>), how far it
    /// is turned (radians), its half-length and half-width in metres, and how strong it is, 0 to 1.
    /// </summary>
    public readonly struct DamageDecal
    {
        public readonly ShipTile Tile;
        public readonly Vector2 Middle, Min, Max;
        public readonly float LongM, WideM, Strength;
        // Metres round the skin here per metre of S.
        readonly float _taper, _cos, _sin;

        /// <summary>Its smaller half-size, metres.</summary>
        public float HalfM => Math.Min(LongM, WideM);

        public DamageDecal(ShipTile tile, Vector2 middle, float turn, float longM, float wideM, float strength, ShipHullFrame hull)
        {
            Tile = tile;
            Middle = middle;
            Strength = strength;
            _taper = hull.Taper(middle.X);
            // Never as much as half way round, or it would run into itself.
            float most = 0.45f * hull.Girth * _taper, shrink = Math.Min(1, most / Math.Max(longM, wideM));
            LongM = longM * shrink;
            WideM = wideM * shrink;
            (_sin, _cos) = MathF.SinCos(turn);
            var reach = new Vector2(MathF.Abs(LongM * _cos) + MathF.Abs(WideM * _sin), (MathF.Abs(LongM * _sin) + MathF.Abs(WideM * _cos)) / _taper);
            Min = middle - reach;
            Max = middle + reach;
        }

        /// <summary>A place on the hull in the mark's own square, -1 to 1 each way inside it.</summary>
        public Vector2 Within(Vector2 hull)
        {
            float x = hull.X - Middle.X, y = (hull.Y - Middle.Y) * _taper;
            return new Vector2((x * _cos + y * _sin) / LongM, (y * _cos - x * _sin) / WideM);
        }
    }

    /// <summary>
    /// How hurt a ship is, for the marks on its 3D hull: its damaged armour plates and its components' average health (1 unhurt).
    /// The marks come from <see cref="Seed"/> (the ship's id) alone: the same ship shows the same ones every frame, and worse
    /// damage keeps the ones it has and adds more, darker.
    /// </summary>
    public sealed record ShipDamage(int Seed, IReadOnlyList<ArmorBreachSegment>? Breaches, double AverageHealth)
    {
        /// <summary>The most marks strewn over a hull by general wear.</summary>
        public const int MaxWear = 28;

        /// <summary>The most scorches along one damaged plate.</summary>
        const int MaxAlongPlate = 3;

        /// <summary>The most scorches round all the damaged plates together; a ship with more broken ones is marked at the worst.</summary>
        public const int MaxScorches = 20;

        public bool Any => Breaches is { Count: > 0 } || Health < 0.995;

        double Health => double.IsFinite(AverageHealth) ? Math.Clamp(AverageHealth, 0, 1) : 1;

        /// <summary>Whether the marks would be the same.</summary>
        public bool Same(ShipDamage other) => Seed == other.Seed && Health == other.Health
            && (ReferenceEquals(Breaches, other.Breaches) || (Breaches ?? Array.Empty<ArmorBreachSegment>()).SequenceEqual(other.Breaches ?? Array.Empty<ArmorBreachSegment>()));

        /// <summary>How worn a hull <paramref name="lengthM"/> long is all over, 0 to 1: its components' lost health, and the share of its sides that is broken armour.</summary>
        public double Severity(double lengthM)
        {
            double broken = 0;
            foreach (var s in Breaches ?? Array.Empty<ArmorBreachSegment>())
                broken += Math.Sqrt((s.X1 - s.X0) * (s.X1 - s.X0) + (s.Y1 - s.Y0) * (s.Y1 - s.Y0)) * Weight(s);
            double share = Math.Min(1, broken / Math.Max(2 * lengthM, 1e-6));
            return 1 - Health * (1 - 0.7 * share);
        }

        // How bad a damaged plate is: 1 for a hole.
        static double Weight(ArmorBreachSegment s) => 1 - Math.Clamp(float.IsFinite(s.Health) ? s.Health : 1, 0, 1);

        /// <summary>The marks on a hull, in the order they are drawn: general wear, then the scorching round each damaged plate.</summary>
        public List<DamageDecal> Decals(ShipHullFrame hull)
        {
            var decals = new List<DamageDecal>();
            if (!Any)
                return decals;
            double severity = Severity(hull.Length);
            float size = Math.Clamp(0.034f * hull.Length, 0.06f, 4);

            // General wear: the first so many of one fixed list, so new damage adds to what is there.
            var random = new ShipRandom((uint)Seed ^ 0x5CA9u);
            int count = (int)Math.Ceiling(MaxWear * severity);
            for (int i = 0; i < count; i++)
            {
                float x = hull.MinX + hull.Length * (0.04f + 0.92f * random.Unit()), s = hull.Girth * (random.Unit() - 0.5f);
                float turn = 2 * MathF.PI * random.Unit(), grow = 0.6f + 0.9f * random.Unit(), dark = 0.65f + 0.35f * random.Unit();
                float strength = dark * (float)(0.45 + 0.55 * severity);
                int kind = random.Next(10);
                decals.Add(kind switch
                {
                    < 4 => new DamageDecal(ShipTile.Pits, new Vector2(x, s), turn, 0.9f * grow * size, 0.9f * grow * size, strength, hull),
                    < 6 => new DamageDecal(ShipTile.Scar, new Vector2(x, s), 0.7f * MathF.Sin(turn), 1.3f * grow * size, 0.6f * grow * size, strength, hull),
                    < 8 => new DamageDecal(kind == 6 ? ShipTile.ScorchA : ShipTile.ScorchB, new Vector2(x, s), turn, grow * size, grow * size, strength, hull),
                    // Soot lies along the ship, blown aft.
                    _ => new DamageDecal(ShipTile.Streak, new Vector2(x, s), MathF.PI, 1.7f * grow * size, 0.55f * grow * size, strength, hull),
                });
            }

            // The worst plates last, so their holes are on top.
            int left = MaxScorches;
            foreach (var plate in (Breaches ?? Array.Empty<ArmorBreachSegment>()).OrderByDescending(Weight).Take(MaxScorches).Reverse())
                Around(plate);
            return decals;

            // The map draws the hole itself as a notch in the plan outline (ArmorBreachMesh); this is the burning round it on the skin,
            // centred on the plate's line down the ship's side, so it shows above and below the notch.
            void Around(ArmorBreachSegment plate)
            {
                float weight = (float)Weight(plate);
                float dx = (float)(plate.X1 - plate.X0), dy = (float)(plate.Y1 - plate.Y0), length = MathF.Sqrt(dx * dx + dy * dy);
                if (!(length > 0) || !(weight > 0))
                    return;
                // The outline runs counter-clockwise: outward is to the plate's right. A plate across the nose or tail goes by the side it is on.
                float middleY = (float)(plate.Y0 + plate.Y1) / 2;
                float side = MathF.Abs(dx) > 0.2f * length ? -dx : middleY;
                float s = hull.Side(side >= 0 ? 1 : -1, 0);
                var own = new ShipRandom((uint)Seed ^ (uint)HashCode(plate));
                float spread = Math.Clamp(0.55f * length, 0.7f * size, 1.8f * size) * (0.75f + 0.5f * weight);
                int marks = Math.Clamp((int)MathF.Ceiling(length / (1.6f * spread)), 1, Math.Max(1, Math.Min(MaxAlongPlate, left)));
                left -= marks;
                for (int i = 0; i < marks; i++)
                {
                    float x = (float)plate.X0 + dx * (i + 0.5f) / marks;
                    float jitter = 0.35f * (own.Unit() - 0.5f) * spread, grow = 0.85f + 0.4f * own.Unit(), turn = 2 * MathF.PI * own.Unit();
                    var tile = own.Next(2) == 0 ? ShipTile.ScorchA : ShipTile.ScorchB;
                    if (weight > 0.45f)
                        decals.Add(new DamageDecal(ShipTile.Streak, new Vector2(x - 1.5f * spread, s + 2 * jitter), MathF.PI, 1.9f * spread * grow, 0.7f * spread, 0.5f + 0.45f * weight, hull));
                    decals.Add(new DamageDecal(tile, new Vector2(x, s + jitter), turn, 1.35f * spread * grow, 1.35f * spread * grow, 0.45f + 0.55f * weight, hull));
                    decals.Add(new DamageDecal(ShipTile.Pits, new Vector2(x + 3 * jitter, s - 2 * jitter), -turn, 1.15f * spread, 1.15f * spread, 0.4f + 0.5f * weight, hull));
                }
            }

            static int HashCode(ArmorBreachSegment p)
            {
                // Its own arithmetic: System.HashCode differs from run to run.
                int h = 17;
                foreach (double v in new[] { p.X0, p.Y0, p.X1, p.Y1 })
                    h = unchecked(h * 486187739 + (int)Math.Round(v * 1000));
                return h;
            }
        }
    }
}
