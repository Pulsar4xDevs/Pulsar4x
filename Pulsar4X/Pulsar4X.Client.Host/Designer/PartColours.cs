using System.Numerics;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Designer-fixes-1218 item 2: the one palette of ship part colours, shared by the ship designer's plan (2D, <see cref="ShipLayoutView"/>)
    /// and the 3D views (<see cref="XRayRenderer.CategoryColour"/>), so a part has the same colour in both. Keyed by the X-ray
    /// renderer's category word (<see cref="DesignModel3D.CategoryOf"/>), which both views get from the part's damage role
    /// (<see cref="DamageRoles.Of"/>).
    /// </summary>
    public static class PartColours
    {
        /// <summary>The colour of a part of <paramref name="category"/> (a <see cref="DesignModel3D.CategoryOf"/> word); null for a word that is no ship part's.</summary>
        public static Vector3? Of(string category) => ShipPartFigures.CategoryColour(category);

        /// <summary>The colour of a part with damage role <paramref name="role"/>.</summary>
        public static Vector3 Of(ModuleRole role) => Of(DesignModel3D.CategoryOf(role))!.Value;

        /// <summary>The X-ray renderer's category word a plan colour group stands for.</summary>
        public static string CategoryOf(LayoutColourGroup group) => group switch
        {
            LayoutColourGroup.Engine => "Engine",
            LayoutColourGroup.Weapon => "Weapon",
            LayoutColourGroup.Magazine => "Magazine",
            LayoutColourGroup.FuelTank => "FuelTank",
            LayoutColourGroup.Sensor => "Sensor",
            LayoutColourGroup.Crew => "Bridge",
            LayoutColourGroup.Power => "Reactor",
            LayoutColourGroup.Cargo => "Cargo",
            _ => "Other",
        };

        /// <summary>The paler shade a contents block (fuel in a tank) is drawn in, in both views: the colour a third of the way to white.</summary>
        public static Vector3 Contents(Vector3 category) => Vector3.Lerp(category, Vector3.One, 0.35f);
    }
}
