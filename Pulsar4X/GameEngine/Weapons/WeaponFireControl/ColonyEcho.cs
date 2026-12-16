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
    /// The torch lights only its spot, beam × range², so a colony larger than that gives back only the spot's share. A colony with
    /// no installations has no echo of its own. Both albedos are at the torch's band only by assumption (visible values; verify).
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
        /// σρ of <paramref name="colony"/>, m², as a torch of <paramref name="beamSr"/> sees it from <paramref name="rangeM"/> (either 0:
        /// the whole colony, no spot limit).
        /// </summary>
        public static double SigmaRho(Entity colony, double rangeM = 0, double beamSr = 0)
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return 0;
            var data = colony.Manager?.Game?.StartingGameData;
            double built = 0, roofs = 0;
            foreach (var (design, count) in instances.DesignsAndComponentCount)
            {
                var (area, albedo) = Of(design, data);
                built += count * area;
                roofs += count * area * albedo;
            }
            if (!(built > 0))
                return 0;
            double ground = 0;
            if (colony.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity != null && info.PlanetEntity.TryGetDataBlob<SystemBodyInfoDB>(out var body))
                ground = Math.Clamp((double)body.Albedo, 0, 1);
            double siteArea = built * (1 + OpenGroundPerBuilt);
            double sigmaRho = roofs + ground * built * OpenGroundPerBuilt;
            double spot = beamSr * rangeM * rangeM;
            if (spot > 0 && siteArea > spot)
                sigmaRho *= spot / siteArea;
            return sigmaRho;
        }
    }
}
