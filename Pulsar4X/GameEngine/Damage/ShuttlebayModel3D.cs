using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Storage;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// Spaceport and shuttlebay rework 1219: the Component Designer's 3D view of a shuttlebay, built from its pack
    /// (<see cref="ShuttlebayPack"/>) alone, plain boxes and cylinders that do not overlap: a cutaway bay open at the top and the
    /// front (floor, deck floors, the aft bulkhead, side walls over the handling strip), every shuttle on its deck (nose inboard,
    /// tail to its door), a split door per column and deck on each side (open to port, the leaves flat out above and below the
    /// opening; closed to starboard), and the cargo handling at the rear (a gantry crane, a conveyor, pallets) with a conveyor down
    /// the aisle between the rows. Ship frame: X along the ship (fore +X), Y across (port +Y), Z up; centred.
    /// View only: the ship's damage scene still builds the bay from its zones. Bay, shuttles and doors are coloured apart.
    /// </summary>
    public static class ShuttlebayModel3D
    {
        public const string BaySlot = "bay", ShuttleSlot = "shuttles", DoorSlot = "doors";

        /// <summary>The bay's solids, in three groups (<see cref="BaySlot"/>, <see cref="ShuttleSlot"/>, <see cref="DoorSlot"/>), and a module for each.</summary>
        public static (List<ModuleVolume3D> Volumes, List<SceneModule> Modules) Build(ShuttlebayPack pack, string name)
        {
            var volumes = new List<ModuleVolume3D>();
            double length = pack.LengthM, width = pack.WidthM, height = pack.HeightM;
            double aft = -length / 2, fore = length / 2, bottom = -height / 2;
            const double plate = 0.12, wall = 0.1, door = 0.15;

            // The bay: floor, deck floors between the decks, the aft bulkhead, and the side walls over the handling strip. No fore
            // bulkhead: the view is a cutaway, so the shuttles show from the front.
            Box(volumes, BaySlot, "stainless-steel", 0, 0, bottom - plate / 2, length, width, plate);
            Box(volumes, BaySlot, "stainless-steel", aft + wall / 2, 0, 0, wall, width, height);
            var (first, _) = pack.Column(0);
            double shuttlesFrom = Math.Max(aft + first * length, aft + wall);
            double strip = shuttlesFrom - aft;
            // A deck's floor under its shuttles, just below the deck (the handling strip is open the full height for the crane).
            for (int d = 1; d < pack.Decks; d++)
                Box(volumes, BaySlot, "aluminium", (shuttlesFrom + fore) / 2, 0, bottom + d * pack.CellZ - 0.04, fore - shuttlesFrom, width - 2 * door, 0.08);
            if (strip > 2 * wall)
                foreach (int side in new[] { 1, -1 })
                    Box(volumes, BaySlot, "stainless-steel", aft + wall + (strip - wall) / 2, side * (width / 2 - wall / 2), 0, strip - wall, wall, height);

            // Cargo handling at the rear: a gantry crane over the strip, a conveyor along it, and pallets.
            if (strip > 0.6)
            {
                double x = aft + strip / 2, span = width - 2 * wall, post = Math.Min(0.3, strip / 4), top = bottom + height - 0.25;
                foreach (int side in new[] { 1, -1 })
                    Box(volumes, BaySlot, "stainless-steel", x, side * (span / 2 - post / 2), (bottom + top - 0.15) / 2, post, post, top - 0.15 - bottom);
                Box(volumes, BaySlot, "stainless-steel", x, 0, top, post, span, 0.3);
                Box(volumes, BaySlot, "aluminium", x, 0, bottom + 0.25, Math.Min(1.2, strip * 0.6), span * 0.8, 0.5);
                double pallet = Math.Min(1.2, strip * 0.5);
                for (int i = -1; i <= 1; i += 2)
                    Box(volumes, BaySlot, "plastic", x, i * span * 0.2, bottom + 0.5 + pallet / 2, pallet, pallet, pallet);
            }

            // A conveyor down the aisle between the two rows (the spare width), on each deck.
            double aisle = width - pack.Rows * pack.CellY;
            if (pack.Rows == 2 && aisle > 0.6)
                for (int d = 0; d < pack.Decks; d++)
                    Box(volumes, BaySlot, "aluminium", (shuttlesFrom + fore) / 2, 0, bottom + d * pack.CellZ + 0.25, fore - shuttlesFrom - 2 * wall,
                        Math.Min(1.2, aisle * 0.6), 0.5);

            // The shuttles: deck by deck, row by row, column by column, as many as the bay carries; nose inboard.
            int placed = 0;
            for (int d = 0; d < pack.Decks && placed < pack.Count; d++)
                for (int k = 0; k < pack.SideBySide && placed < pack.Count; k++)
                    foreach (int side in pack.Rows == 1 ? new[] { 0 } : new[] { 1, -1 })
                    {
                        if (placed >= pack.Count)
                            break;
                        var (from, to) = pack.Column(k);
                        double x = aft + (from + to) / 2 * length;
                        double y = side == 0 ? 0 : side * (width / 2 - door - pack.GapM / 2 - pack.ShuttleLengthM / 2);
                        double z = bottom + d * pack.CellZ + pack.GapM / 2 + pack.ShuttleHeightM / 2;
                        Shuttle(volumes, pack, x, y, z, side == 0 ? 1 : -side);
                        placed++;
                    }

            // The doors: a split door per column on each side, an upper and a lower leaf for each deck. To port they stand open, the
            // upper leaf swung up and the lower swung down, each flat out from its hinge (one deck's lower leaf just above the plane
            // the deck below's upper leaf lies just under); to starboard they are closed, set in from the skin.
            for (int k = 0; k < pack.SideBySide; k++)
            {
                var (from, to) = pack.Column(k);
                double x = aft + (from + to) / 2 * length, w = (to - from) * length - 0.1;
                for (int d = 0; d < pack.Decks; d++)
                {
                    double z0 = bottom + d * pack.CellZ, leaf = pack.CellZ / 2 - 0.05;
                    Box(volumes, DoorSlot, "titanium", x, width / 2 + leaf / 2, z0 + pack.CellZ - door / 2, w, leaf, door);
                    Box(volumes, DoorSlot, "titanium", x, width / 2 + leaf / 2, z0 + door / 2, w, leaf, door);
                    Box(volumes, DoorSlot, "titanium", x, -(width / 2 - door / 2), z0 + 0.025 + leaf / 2, w, door, leaf);
                    Box(volumes, DoorSlot, "titanium", x, -(width / 2 - door / 2), z0 + pack.CellZ - 0.025 - leaf / 2, w, door, leaf);
                }
            }

            // The roles pick the colours only: the bay a cargo brown, the shuttles a crew blue, the doors a structure yellow.
            var modules = new List<SceneModule>
            {
                new(BaySlot, BaySlot, name + ": bay and cargo handling", ModuleRole.Cargo, 0, 0, 0, ModuleMount.Internal, Array.Empty<ModuleRole>()),
                new(ShuttleSlot, ShuttleSlot, pack.Count == 1 ? "1 shuttle" : pack.Count + " shuttles", ModuleRole.Crew, 0, 0, 0, ModuleMount.Internal, Array.Empty<ModuleRole>()),
                new(DoorSlot, DoorSlot, "bay doors (open to port, closed to starboard)", ModuleRole.Structure, 0, 0, 0, ModuleMount.Internal, Array.Empty<ModuleRole>()),
            };
            return (volumes, modules);
        }

        /// <summary>One shuttle across the ship: a domed body (its length across, its width along the ship), a wing slab and a tail fin.</summary>
        static void Shuttle(List<ModuleVolume3D> volumes, ShuttlebayPack pack, double x, double y, double z, int noseToward)
        {
            double l = pack.ShuttleLengthM, w = pack.ShuttleWidthM, h = pack.ShuttleHeightM;
            double body = Math.Min(w * 0.55, h * 0.8);
            Add(volumes, ShuttleSlot, "aluminium", new ZoneSolid3D(SolidForm.Cylinder, new Vec3d(x, y, z + h * 0.05), new Vec3d(0, noseToward, 0),
                l, body, Math.Min(h * 0.7, body), 0) { Domed = true });
            Box(volumes, ShuttleSlot, "titanium", x, y - noseToward * l * 0.12, z - h * 0.25, w, l * 0.45, h * 0.08);
            Box(volumes, ShuttleSlot, "titanium", x, y - noseToward * l * 0.38, z + h * 0.2, w * 0.08, l * 0.18, h * 0.45);
        }

        static void Box(List<ModuleVolume3D> volumes, string slot, string material, double x, double y, double z, double lx, double ly, double lz)
        {
            if (lx <= 0 || ly <= 0 || lz <= 0)
                return;
            Add(volumes, slot, material, new ZoneSolid3D(SolidForm.Column, new Vec3d(x, y, z), new Vec3d(1, 0, 0), lx, ly, lz, lx * ly * lz));
        }

        static void Add(List<ModuleVolume3D> volumes, string slot, string material, ZoneSolid3D solid)
        {
            // The bounding box of the solid: along its axis its length, across it its width (the axis is X or Y here).
            bool alongY = Math.Abs(solid.AxisM.Y) > 0.5;
            double hx = (alongY ? solid.WidthM : solid.LengthM) / 2, hy = (alongY ? solid.LengthM : solid.WidthM) / 2;
            volumes.Add(new ModuleVolume3D(slot, solid.CenterM, new Vec3d(hx, hy, solid.HeightM / 2), material, 0, BlockContents.Structure)
            {
                Solid = solid with { VolumeM3 = solid.VolumeM3 > 0 ? solid.VolumeM3 : Math.PI / 4 * solid.LengthM * solid.WidthM * solid.HeightM },
                VolumeM3 = solid.VolumeM3,
            });
        }
    }
}
