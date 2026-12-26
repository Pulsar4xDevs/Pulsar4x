using System;
using Pulsar4X.Blueprints;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// A missile's armour skin (<see cref="OrdnanceDesign.Armor"/>): an armor.json type, as a ship's, laid over the body cylinder's sides
    /// and its nose, <c>t</c> thick. The tail is left open for the nozzle. The skin is outside the body, so it adds 2t to the
    /// diameter and t to the length a launcher sees.
    /// </summary>
    public static class MissileArmor
    {
        /// <summary>
        /// Mass of the skin, kg: a tube of mean diameter D + t over the body's length L, and a nose disc of the outer diameter D + 2t,
        /// both <paramref name="thickness_m"/> thick, at <paramref name="density_kgm3"/>.
        /// </summary>
        public static double Mass_kg(double bodyDiameter_m, double bodyLength_m, double thickness_m, double density_kgm3)
        {
            if (!(thickness_m > 0) || !(density_kgm3 > 0) || !(bodyDiameter_m > 0))
                return 0;
            double side = Math.PI * (bodyDiameter_m + thickness_m) * Math.Max(0, bodyLength_m);
            double r = bodyDiameter_m / 2 + thickness_m;
            double nose = Math.PI * r * r;
            return density_kgm3 * thickness_m * (side + nose);
        }

        /// <summary>
        /// Density of an armour, kg/m^3, as a ship's armour (<see cref="ShipDesign.ArmorDensity"/>): its PartMat's; without the mod data
        /// (<paramref name="modData"/> null, a remote client) or a PartMat, its resource's bulk density as a cargo good, and the armour's
        /// own <see cref="ArmorBlueprint.Density"/> when the resource is not a known good.
        /// </summary>
        public static double Density_kgm3(ArmorBlueprint armor, FactionDataStore? data, ModDataStore? modData)
        {
            if (modData != null && MaterialTable.PartMatOf(modData, armor) is { Density: > 0 } partMat)
                return partMat.Density;
            if (data != null && !string.IsNullOrEmpty(armor.ResourceID))
            {
                var good = data.CargoGoods.GetAny(armor.ResourceID) ?? data.LockedCargoGoods.GetAny(armor.ResourceID);
                if (good != null && good.MassPerUnit > 0 && good.VolumePerUnit > 0)
                    return good.MassPerUnit / good.VolumePerUnit;
            }
            return armor.Density;
        }
    }
}
