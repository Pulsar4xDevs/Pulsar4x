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
        public static Vector3? Of(string category) => category switch
        {
            "Reactor" => new Vector3(0.70f, 0.45f, 0.95f),
            "Engine" => new Vector3(0.95f, 0.50f, 0.15f),
            "FuelTank" => new Vector3(0.25f, 0.80f, 0.35f),
            "Magazine" => new Vector3(0.95f, 0.30f, 0.80f),
            "Bridge" => new Vector3(0.30f, 0.55f, 1.00f),
            "Sensor" => new Vector3(0.25f, 0.85f, 0.90f),
            "Weapon" => new Vector3(0.90f, 0.20f, 0.25f),
            "Cargo" => new Vector3(0.60f, 0.45f, 0.28f),
            // Structural supports: bright, as they are thin.
            "Structure" => new Vector3(1.00f, 0.85f, 0.30f),
            // Hull sections, and a part being dragged onto one (HullAssemblyEditor).
            "HullSection" => new Vector3(0.72f, 0.76f, 0.84f),
            "HullSectionGood" => new Vector3(0.35f, 0.95f, 0.55f),
            "HullSectionTight" => new Vector3(1.00f, 0.65f, 0.20f),
            "HullSectionLoose" => new Vector3(0.65f, 0.70f, 0.80f),
            "GhostGood" => new Vector3(0.35f, 0.95f, 0.55f),
            "GhostTight" => new Vector3(1.00f, 0.65f, 0.20f),
            "GhostLoose" => new Vector3(0.65f, 0.70f, 0.80f),
            "Other" => new Vector3(0.58f, 0.60f, 0.66f),
            _ => null,
        };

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
