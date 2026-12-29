using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>How a body is drawn on the map, by its radius on screen (docs/plans/map-3d.md §2.3).</summary>
    public enum BodyLod
    {
        /// <summary>A flat dot in the body's mean colour.</summary>
        Dot,
        /// <summary>A disc in the mean colour with a lit and a dark half (<see cref="LitDisc"/>).</summary>
        Disc,
        /// <summary>A textured, lit, turning sphere with a 512 × 256 texture (geometry by <see cref="MapLod.MeshSegments"/>, or a
        /// <see cref="SpherePatch"/> from <see cref="MapLod.PatchMinPx"/>).</summary>
        Sphere,
        /// <summary>The same with a 2048 × 1024 texture.</summary>
        FineSphere,
    }

    /// <summary>The map's level-of-detail thresholds (first guesses, tuned by eye).</summary>
    public static class MapLod
    {
        /// <summary>Hull length on screen from which a ship's 3D model fades in over its flat hull (fully in at 1.25 times).</summary>
        public const double ShipModelMinPx = 64;
        /// <summary>Length on screen (px) from which a missile is drawn in 3D (MissileModel): lower than a ship's, since a
        /// few-metre missile is under 70 px long even at the zoom cap.</summary>
        public const double MissileModelMinPx = 24;
        /// <summary>Hull length on screen from which the fine 3D model is drawn instead of the coarse one.</summary>
        public const double ShipFineMinPx = 256;
        /// <summary>Hull length on screen from which the fine model has all its parts' detail; below it, down to <see cref="ShipFineMinPx"/>, the model's <see cref="ShipMapModel.Mid"/>.</summary>
        public const double ShipDetailMinPx = 450;
        /// <summary>Pixels per metre from which even a shorter ship has all its parts' detail, near the closest zoom.</summary>
        public const double ShipDetailPpm = 14;

        /// <summary>A jump point's nominal radius, metres: its rift's outer edge. The point itself has no size in the game; this is
        /// a few dozen ships across, so a fleet waiting at one shows against it.</summary>
        public const double JumpPointRadiusM = 5000;
        /// <summary>Radius on screen of a jump point's rift from which it fades in in 3D over the flat icon (fully in at 1.25 times).</summary>
        public const double JumpPointModelMinPx = 32;

        public const double BodyDiscMinPx = 3;
        public const double BodySphereMinPx = 48;
        public const double BodyFineMinPx = 400;

        /// <summary>Segments round a lumpy small body's mesh.</summary>
        public const int SphereSegments = 32;
        /// <summary>Radius on screen from which a round body is drawn as a <see cref="SpherePatch"/> (a grid of small cells over
        /// the window) instead of a <see cref="SphereMesh"/>, whose triangles would show as facets.</summary>
        public const double PatchMinPx = 200;
        public const int SphereTextureWidth = 512;
        public const int FineTextureWidth = 2048;

        public static BodyLod ForBody(double radiusPx)
            => radiusPx < BodyDiscMinPx ? BodyLod.Dot
             : radiusPx < BodySphereMinPx ? BodyLod.Disc
             : radiusPx < BodyFineMinPx ? BodyLod.Sphere
             : BodyLod.FineSphere;

        /// <summary>How far a jump point has gone over from its flat icon to its 3D rift, 0 to 1, by the rift's radius on screen.</summary>
        public static double JumpPointBlend(double radiusPx)
            => Math.Clamp((radiusPx - JumpPointModelMinPx) / (0.25 * JumpPointModelMinPx), 0, 1);

        /// <summary>Segments round the equator of a round body's mesh at this radius on screen (half as many pole to pole):
        /// edges of 10 px at most below <see cref="PatchMinPx"/>.</summary>
        public static int MeshSegments(double radiusPx) => radiusPx < 50 ? 32 : radiusPx < 100 ? 64 : 128;

        /// <summary>
        /// The zoom (pixels per AU) at which <paramref name="entity"/> starts to be drawn in 3D: its render distance (map-zoom item 2).
        /// A body or star from <see cref="BodySphereMinPx"/> of radius on screen (a lit, turning sphere instead of a disc); a ship
        /// from <see cref="ShipModelMinPx"/> of hull length (its 3D model starts to fade in over the flat hull); a missile from
        /// <see cref="ShipModelMinPx"/> of body length (its 3D model); a jump point from <see cref="JumpPointModelMinPx"/> of radius. 0 for anything with no 3D look (a colony, a point of
        /// interest, a salvo).
        /// </summary>
        public static double RenderZoom(EntitySnapshot entity)
        {
            const double MetresPerAu = 1.495978707e11;
            if (entity.HasView<BodyView>() || entity.HasView<StarView>())
            {
                double r = entity.GetView<MassVolumeView>()?.RadiusMetres ?? 0;
                return r > 0 ? BodySphereMinPx * MetresPerAu / r : 0;
            }
            if (entity.GetView<ShipView>() is { } ship)
            {
                double length = ship.HullOutlineM is { Count: >= 6 } outline ? TrueScaleOutline.Extent(outline as double[] ?? System.Linq.Enumerable.ToArray(outline)).lengthM : 0;
                return length > 0 ? ShipModelMinPx * MetresPerAu / length : 0;
            }
            if (entity.GetView<ProjectileView>() is { } missile)
            {
                var (length, _) = TrueScaleOutline.MissileDimensions(missile.BodyLengthM, missile.BodyRadiusM, entity.GetView<MassVolumeView>()?.MassKg ?? 0);
                return length > 0 ? MissileModelMinPx * MetresPerAu / length : 0;
            }
            if (entity.HasView<JumpPointView>())
                return JumpPointModelMinPx * MetresPerAu / JumpPointRadiusM;
            return 0;
        }

        /// <summary>Texture width for a sphere LOD (the height is half).</summary>
        public static int TextureWidth(BodyLod lod) => lod == BodyLod.FineSphere ? FineTextureWidth : SphereTextureWidth;
    }
}
