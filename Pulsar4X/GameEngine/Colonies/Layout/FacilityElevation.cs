using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// One rectangle of a facility's side elevation, metres about the facility's middle (X east along its length, -L/2..L/2)
    /// and up from the ground (Y, 0 = ground; below 0 is underground). <see cref="Zone"/> is the shape zone it belongs to;
    /// a zone's mass is shared over its pieces by area. A <see cref="Shell"/> piece is walls round a hollow, <see cref="WallM"/> thick.
    /// </summary>
    public sealed record ElevationPiece(int Zone, Rect2d RectM, bool Shell = false, double WallM = 0);

    /// <summary>
    /// A facility seen side-on: its <see cref="Pieces"/>, the <see cref="Cuts"/> it digs out of the ground (pits, and the room
    /// a buried piece stands in), the top of its highest piece and the bottom of its deepest cut or piece, metres.
    /// </summary>
    public sealed record FacilityElevation(IReadOnlyList<ElevationPiece> Pieces, IReadOnlyList<Rect2d> Cuts, double TopM, double BottomM)
    {
        /// <summary>
        /// The side elevation of a ground installation's <paramref name="shape"/> at <paramref name="footprint"/>. Each zone keeps
        /// its plan's east-west span and stands up as its <see cref="ZoneRise"/> says (<see cref="FacilityElevations.RiseOf"/> when
        /// it has none), Base and Top times the footprint's height. Deterministic.
        /// </summary>
        public static FacilityElevation Of(ComponentShapeSpec shape, FacilityFootprint footprint)
            => FacilityElevations.Build(shape, footprint);
    }

    /// <summary>The rules that stand a facility's plan zones up into a side elevation (see <see cref="FacilityElevation"/>).</summary>
    public static class FacilityElevations
    {
        /// <summary>Thinnest wall of a hollow piece, metres.</summary>
        public const double MinWallM = 0.3;
        /// <summary>Thickest wall a zone gets without its own WallM or rim, metres.</summary>
        public const double MaxDefaultWallM = 3;
        /// <summary>Default wall as a share of the smaller of the zone's span and height.</summary>
        public const double WallShare = 0.04;
        /// <summary>Steps a dome, tower, heap or pit is drawn in.</summary>
        public const int Steps = 4;
        /// <summary>Thinnest piece, metres: a Top that would give less (a pad, a field) still stands this tall.</summary>
        public const double MinPieceM = 0.3;
        /// <summary>A shell zone at least this share of the envelope both ways is a perimeter: a low wall.</summary>
        public const double PerimeterShare = 0.9;
        /// <summary>Height of a derived perimeter wall or contents block, share of the site's height.</summary>
        public const double PerimeterTop = 0.15, ContentsTop = 0.8;

        /// <summary>
        /// The rise a zone without one gets from its plan: stored goods a block 0.8 high (inside its walls); a shell round the
        /// whole site a low wall; any other shell a hall; a disc or bell a dome; a rect a block, all to the full height.
        /// </summary>
        public static ZoneRise RiseOf(ShapeZone zone)
        {
            if (zone.Rise != null)
                return zone.Rise;
            if (zone.Contents != null)
                return new ZoneRise { Form = RiseForm.Block, Top = ContentsTop };
            return zone.Op switch
            {
                ZoneOp.Shell when zone.W >= PerimeterShare && zone.H >= PerimeterShare => new ZoneRise { Form = RiseForm.Wall, Top = PerimeterTop },
                ZoneOp.Shell => new ZoneRise { Form = RiseForm.Hall },
                ZoneOp.Disc or ZoneOp.Bell => new ZoneRise { Form = RiseForm.Dome },
                _ => new ZoneRise { Form = RiseForm.Block },
            };
        }

        internal static FacilityElevation Build(ComponentShapeSpec shape, FacilityFootprint footprint)
        {
            double length = footprint.LengthM, height = footprint.HeightM > 0 ? footprint.HeightM : 1;
            var pieces = new List<ElevationPiece>();
            var cuts = new List<Rect2d>();
            for (int i = 0; i < shape.Zones.Count; i++)
            {
                var zone = shape.Zones[i];
                var rise = RiseOf(zone);
                double x0 = (zone.X - 0.5) * length, x1 = (zone.X + zone.W - 0.5) * length;
                if (!(x1 > x0) || !double.IsFinite(x0) || !double.IsFinite(x1))
                    continue;
                if (rise.WidthM is double width && width > 0 && width < x1 - x0)
                {
                    double mid = (x0 + x1) / 2;
                    (x0, x1) = (mid - width / 2, mid + width / 2);
                }
                double b = rise.Base * height, t = rise.Top * height;
                if (rise.Form != RiseForm.Pit && t - b < MinPieceM)
                    t = b + MinPieceM;
                double wall = WallOf(zone, rise, footprint, x1 - x0, Math.Abs(t - b));
                int before = pieces.Count;
                Stand(pieces, cuts, i, rise.Form, x0, x1, b, t, wall);
                // A piece below the ground stands in a hole dug for it.
                for (int k = before; k < pieces.Count; k++)
                {
                    var r = pieces[k].RectM;
                    if (r.Y < 0)
                        cuts.Add(new Rect2d(r.X, r.Y, r.Width, Math.Min(r.MaxY, 0) - r.Y));
                }
            }
            double top = 0, bottom = 0;
            foreach (var p in pieces)
            {
                top = Math.Max(top, p.RectM.MaxY);
                bottom = Math.Min(bottom, p.RectM.Y);
            }
            foreach (var c in cuts)
                bottom = Math.Min(bottom, c.Y);
            return new FacilityElevation(pieces, cuts, top, bottom);
        }

        /// <summary>The wall of a hollow piece: the rise's WallM, else a Shell zone's plan rim, else a share of its size; never more than a quarter of the span or a third of the height.</summary>
        static double WallOf(ShapeZone zone, ZoneRise rise, FacilityFootprint footprint, double span, double height)
        {
            double wall = rise.WallM is double w && w > 0 ? w
                : zone.Op == ZoneOp.Shell && zone.Thickness > 0 ? zone.Thickness * Math.Min(footprint.LengthM, footprint.WidthM)
                : Math.Clamp(WallShare * Math.Min(span, height), MinWallM, MaxDefaultWallM);
            return Math.Max(Math.Min(wall, Math.Min(span / 4, height > 0 ? height / 3 : wall)), 1e-3);
        }

        static void Stand(List<ElevationPiece> pieces, List<Rect2d> cuts, int zone, RiseForm form, double x0, double x1, double b, double t, double wall)
        {
            double span = x1 - x0, h = t - b, c = (x0 + x1) / 2;
            void Solid(double a0, double a1, double z0, double z1)
            {
                if (a1 - a0 > 1e-9 && z1 - z0 > 1e-9)
                    pieces.Add(new ElevationPiece(zone, new Rect2d(a0, z0, a1 - a0, z1 - z0)));
            }
            switch (form)
            {
                case RiseForm.Hall:
                    pieces.Add(new ElevationPiece(zone, new Rect2d(x0, b, span, h), true, wall));
                    break;
                case RiseForm.Sawtooth:
                {
                    // Walls to 70 % of the height, then a row of teeth: a low full-width step and a high step on the north light side.
                    double eaves = b + 0.7 * h, mid = b + 0.85 * h;
                    pieces.Add(new ElevationPiece(zone, new Rect2d(x0, b, span, eaves - b), true, wall));
                    int teeth = Math.Clamp((int)Math.Round(span / Math.Max(1.5 * 0.7 * h, 1e-9)), 2, 8);
                    double bay = span / teeth;
                    for (int k = 0; k < teeth; k++)
                    {
                        double a = x0 + k * bay;
                        Solid(a, a + bay, eaves, mid);
                        Solid(a + bay / 2, a + bay, mid, t);
                    }
                    break;
                }
                case RiseForm.Dome:
                {
                    // Steps of a half ellipse: each step's walls reach in to the next step's, the last step is capped.
                    double Half(int k) => span / 2 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((k + 0.5) / Steps, 2)));
                    for (int k = 0; k < Steps; k++)
                    {
                        double z0 = b + h * k / Steps, z1 = b + h * (k + 1) / Steps;
                        double hw = Half(k);
                        if (k == Steps - 1)
                        {
                            double capW = Math.Min(wall, (z1 - z0) / 2);
                            Solid(c - hw, c - hw + wall, z0, z1 - capW);
                            Solid(c + hw - wall, c + hw, z0, z1 - capW);
                            Solid(c - hw, c + hw, z1 - capW, z1);
                            break;
                        }
                        double inner = Math.Max(Half(k + 1) - wall, 0);
                        Solid(c - hw, c - inner, z0, z1);
                        Solid(c + inner, c + hw, z0, z1);
                    }
                    break;
                }
                case RiseForm.Tower:
                {
                    // Open-topped walls, pinched to 70 % of the width at about two thirds of the height.
                    double Half(int k) => span / 2 * (1 - 0.3 * Math.Sin(Math.PI * Math.Min((k + 0.5) / Steps * 0.75, 1)));
                    for (int k = 0; k < Steps; k++)
                    {
                        double z0 = b + h * k / Steps, z1 = b + h * (k + 1) / Steps;
                        double hw = Half(k), next = k + 1 < Steps ? Half(k + 1) : hw;
                        double outer = Math.Max(hw, next), inner = Math.Min(hw, next) - wall;
                        Solid(c - outer, c - inner, z0, z1);
                        Solid(c + inner, c + outer, z0, z1);
                    }
                    break;
                }
                case RiseForm.Mast:
                {
                    double leg = Math.Min(Math.Max(wall, 0.08 * span), span / 3);
                    double head = Math.Min(Math.Max(0.1 * h, wall), h / 3);
                    Solid(x0, x0 + leg, b, t - head);
                    Solid(x1 - leg, x1, b, t - head);
                    Solid(x0 + leg, x1 - leg, b + 0.5 * h - wall / 2, b + 0.5 * h + wall / 2);
                    Solid(x0, x1, t - head, t);
                    break;
                }
                case RiseForm.Heap:
                    for (int k = 0; k < Steps; k++)
                    {
                        double hw = span / 2 * (1 - (double)k / Steps);
                        Solid(c - hw, c + hw, b + h * k / Steps, b + h * (k + 1) / Steps);
                    }
                    break;
                case RiseForm.Pit:
                {
                    // Benched: each step down is narrower; the floor carries the zone's mass (spoil, plant).
                    double depth = Math.Max(-b, MinPieceM);
                    for (int k = 0; k < Steps; k++)
                    {
                        double hw = span / 2 * (1 - 0.6 * k / Steps);
                        cuts.Add(new Rect2d(c - hw, -depth * (k + 1) / Steps, 2 * hw, depth / Steps));
                    }
                    double floorHalf = span / 2 * (1 - 0.6 * (Steps - 1) / Steps);
                    Solid(c - floorHalf, c + floorHalf, -depth, -depth + Math.Min(wall, depth / (2 * Steps)));
                    break;
                }
                case RiseForm.Shaft:
                {
                    // Straight down: the hole is the whole span, lined both sides, a sump plug on its floor. The lining stands
                    // below the ground, so the hole is dug for it with the rest.
                    double depth = Math.Max(-b, MinPieceM);
                    cuts.Add(new Rect2d(x0, -depth, span, depth));
                    Solid(x0, x0 + wall, -depth, 0);
                    Solid(x1 - wall, x1, -depth, 0);
                    Solid(x0 + wall, x1 - wall, -depth, -depth + wall);
                    break;
                }
                case RiseForm.Wall:
                    Solid(x0, x0 + wall, b, t);
                    Solid(x1 - wall, x1, b, t);
                    break;
                default:
                    Solid(x0, x1, b, t);
                    break;
            }
        }
    }
}
