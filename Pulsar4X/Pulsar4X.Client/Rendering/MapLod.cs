using System;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>How a body is drawn on the map, by its radius on screen (docs/plans/map-3d.md §2.3).</summary>
    public enum BodyLod
    {
        /// <summary>A flat dot in the body's mean colour.</summary>
        Dot,
        /// <summary>A disc in the mean colour with a lit and a dark half (<see cref="LitDisc"/>).</summary>
        Disc,
        /// <summary>A textured, lit, turning sphere at <see cref="MapLod.SphereSegments"/> and a 512 × 256 texture.</summary>
        Sphere,
        /// <summary>The same at <see cref="MapLod.FineSphereSegments"/> and a 2048 × 1024 texture.</summary>
        FineSphere,
    }

    /// <summary>The map's level-of-detail thresholds (first guesses, tuned by eye).</summary>
    public static class MapLod
    {
        /// <summary>Hull length on screen from which a ship's 3D model fades in over its flat hull (fully in at 1.25 times).</summary>
        public const double ShipModelMinPx = 64;
        /// <summary>Hull length on screen from which the fine 3D model is drawn instead of the coarse one.</summary>
        public const double ShipFineMinPx = 256;

        public const double BodyDiscMinPx = 3;
        public const double BodySphereMinPx = 48;
        public const double BodyFineMinPx = 400;

        public const int SphereSegments = 32;
        public const int FineSphereSegments = 64;
        public const int SphereTextureWidth = 512;
        public const int FineTextureWidth = 2048;

        public static BodyLod ForBody(double radiusPx)
            => radiusPx < BodyDiscMinPx ? BodyLod.Dot
             : radiusPx < BodySphereMinPx ? BodyLod.Disc
             : radiusPx < BodyFineMinPx ? BodyLod.Sphere
             : BodyLod.FineSphere;

        /// <summary>Segments round the equator for a sphere LOD (half as many pole to pole).</summary>
        public static int Segments(BodyLod lod) => lod == BodyLod.FineSphere ? FineSphereSegments : SphereSegments;

        /// <summary>Texture width for a sphere LOD (the height is half).</summary>
        public static int TextureWidth(BodyLod lod) => lod == BodyLod.FineSphere ? FineTextureWidth : SphereTextureWidth;
    }
}
