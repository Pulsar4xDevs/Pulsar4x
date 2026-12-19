using System;
using System.Runtime.CompilerServices;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// What a fire control's torch gets back from a colony (docs/plans/space-to-ground-combat.md, Targeting): its albedo × cross
    /// section σρ, m², for the normal echo and signal to noise of <see cref="FireControlTracking"/>. Seen from orbit a colony is its
    /// roofs and the ground between them:
    /// <list type="bullet">
    /// <item>each installation: its plan area (<see cref="FacilityFootprints"/>) × its Site's <see cref="Pulsar4X.Ships.Shapes.ShapeSite.Albedo"/>
    /// (the mod data; <see cref="SensorProfileDB.DefaultReflectivity"/> when it gives none);</item>
    /// <item>the open ground between them, <see cref="OpenGroundPerBuilt"/> times their area, × the body's own albedo
    /// (<see cref="SystemBodyInfoDB.Albedo"/>, the mod data): a bare surface, weaker than the roofs.</item>
    /// </list>
    /// The torch lights only its spot, beam × range², so a colony larger than that gives back only the spot's share; a colony smaller
    /// than it shares the spot with bare ground, whose echo (ground clutter) it must stand out from (<see cref="SignalToClutterAndNoise"/>).
    /// A colony with no installations has no echo of its own. Both albedos are at the torch's band only by assumption (visible values; verify).
    /// </summary>
    public static class ColonyEcho
    {
        /// <summary>Open ground (streets, yards, gaps) round a colony's buildings, per square metre built (Pulsar's choice).</summary>
        public const double OpenGroundPerBuilt = 1;

        static readonly ConditionalWeakTable<ComponentDesign, Tuple<double, double>> AreaAndAlbedo = new();

        /// <summary>The plan area, m², and the albedo of one <paramref name="design"/> installed on a colony.</summary>
        public static (double AreaM2, double Albedo) Of(ComponentDesign design, ModDataStore? data)
        {
            if (!AreaAndAlbedo.TryGetValue(design, out var known))
            {
                var shape = FacilityFootprints.ShapeOf(design, data);
                double area = FacilityFootprints.Of(design, data).AreaM2;
                double albedo = shape.Site is { Albedo: > 0 } site ? site.Albedo : SensorProfileDB.DefaultReflectivity;
                known = Tuple.Create(double.IsFinite(area) ? Math.Max(0, area) : 0, Math.Clamp(albedo, 0, 1));
                AreaAndAlbedo.AddOrUpdate(design, known);
            }
            return (known.Item1, known.Item2);
        }

        /// <summary>
        /// A colony seen from above: its σρ, m² (roofs and the open ground between them), its site's area, m² (built and open ground),
        /// and the albedo of the bare ground round it (the body's).
        /// </summary>
        public readonly record struct Site(double SigmaRho, double AreaM2, double GroundAlbedo)
        {
            /// <summary>Its σρ inside a torch spot of <paramref name="spotM2"/> (0: the whole colony): a site wider than the spot gives back only the spot's share.</summary>
            public double SigmaRhoIn(double spotM2) => spotM2 > 0 && AreaM2 > spotM2 ? SigmaRho * spotM2 / AreaM2 : SigmaRho;

            /// <summary>
            /// The ground clutter in a spot of <paramref name="spotM2"/>: σρ of the bare ground the spot lights round the colony (the
            /// spot less the colony's site, × the ground's albedo), m². It echoes back with the colony; 0 once the site fills the spot.
            /// </summary>
            public double ClutterIn(double spotM2) => GroundAlbedo * Math.Max(0, spotM2 - AreaM2);
        }

        /// <summary>The <see cref="Site"/> of <paramref name="colony"/>; all 0 with no installations.</summary>
        public static Site SiteOf(Entity colony)
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return default;
            var data = colony.Manager?.Game?.StartingGameData;
            double built = 0, roofs = 0;
            foreach (var (design, count) in instances.DesignsAndComponentCount)
            {
                var (area, albedo) = Of(design, data);
                built += count * area;
                roofs += count * area * albedo;
            }
            if (!(built > 0))
                return default;
            double ground = 0;
            if (colony.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity != null && info.PlanetEntity.TryGetDataBlob<SystemBodyInfoDB>(out var body))
                ground = Math.Clamp((double)body.Albedo, 0, 1);
            return new Site(roofs + ground * built * OpenGroundPerBuilt, built * (1 + OpenGroundPerBuilt), ground);
        }

        /// <summary>
        /// σρ of <paramref name="colony"/>, m², as a torch of <paramref name="beamSr"/> sees it from <paramref name="rangeM"/> (either 0:
        /// the whole colony, no spot limit).
        /// </summary>
        public static double SigmaRho(Entity colony, double rangeM = 0, double beamSr = 0) => SiteOf(colony).SigmaRhoIn(beamSr * rangeM * rangeM);

        /// <summary>
        /// The signal to clutter and noise of <paramref name="torch"/>'s echo off <paramref name="site"/> from <paramref name="rangeM"/>
        /// (strike-3, item 4): the colony's echo over the bare ground's in the same spot (<see cref="Site.ClutterIn"/>) plus the
        /// receiver's noise, S / (C + N) = (S/N) / (1 + C/N). It locks at 1. A large colony stands out of its ground; a small outpost
        /// in a wide spot is lost in it until the spot narrows (closer, or a narrower beam), since the spot's ground grows as range².
        /// </summary>
        public static double SignalToClutterAndNoise(FireControlTorch torch, Site site, double rangeM)
        {
            double spot = torch.Beam_sr * rangeM * rangeM;
            return torch.SignalToNoise(site.SigmaRhoIn(spot), rangeM) / (1 + torch.SignalToNoise(site.ClutterIn(spot), rangeM));
        }

        /// <summary>
        /// The range <paramref name="torch"/> locks <paramref name="site"/> from, m: where <see cref="SignalToClutterAndNoise"/> falls to
        /// 1 (it only falls with range), bisected below the lock range on noise alone.
        /// </summary>
        public static double LockRange_m(FireControlTorch torch, Site site)
        {
            double lo = 0, hi = torch.LockRange_m(site.SigmaRho);
            if (!(hi > 0) || !double.IsFinite(hi))
                return 0;
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo + hi) / 2;
                if (SignalToClutterAndNoise(torch, site, mid) >= 1)
                    lo = mid;
                else
                    hi = mid;
            }
            return lo;
        }
    }
}
