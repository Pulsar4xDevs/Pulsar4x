using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// Where a ship's engine plumes leave (<see cref="EngineNozzle"/>), read from its 3D model (<see cref="DesignModel3D"/>, or an
    /// engine's replay model): the lip of every <see cref="SolidForm.Bell"/> of an "Engine" module (the bell's aft end, profile
    /// station 0, see <see cref="ZoneSolid3D.Profile"/>), pointing aft along the bell's axis. An engine module with no bell (a
    /// drive drawn as a cylinder) gives the aft end of its aft-most solid instead. A warp or jump drive (its ring, a torus) gives
    /// none; nor a module the engine packed as a box only. Used by the map's ship model (<see cref="ShipMapModel.Nozzles"/>) and
    /// the X-ray views.
    /// </summary>
    public static class EngineNozzles
    {
        /// <summary>The model's engine nozzles, in module order.</summary>
        public static IReadOnlyList<EngineNozzle> Of(ReplayModel3D? model)
        {
            var nozzles = new List<EngineNozzle>();
            if (model == null)
                return nozzles;
            foreach (var module in model.Modules)
            {
                if (module.Category != "Engine" || module.Solids is not { Count: > 0 } solids)
                    continue;
                if (solids.Any(s => s.Solid.Form == SolidForm.Torus))
                    continue;
                bool anyBell = false;
                foreach (var s in solids)
                {
                    // Only the piece that holds the lip (a bell split between contents blocks has one starting at 0).
                    if (s.Solid.Form != SolidForm.Bell || s.SpanFrom > 1e-9)
                        continue;
                    anyBell = true;
                    double lipWidth = s.Solid.Profile is { Count: > 0 } profile ? profile[0].Y : 1;
                    nozzles.Add(AftEnd(s.Solid, lipWidth));
                }
                if (anyBell)
                    continue;
                // No bell: the aft end of the solid that reaches furthest astern along its own axis.
                ReplaySolid3D? aftMost = null;
                double best = double.MaxValue;
                foreach (var s in solids)
                {
                    if (s.IsContents)
                        continue;
                    var (ax, ay) = Axis(s.Solid);
                    double reach = AftEndX(s.Solid, ax, ay);
                    if (reach < best)
                    {
                        best = reach;
                        aftMost = s;
                    }
                }
                if (aftMost != null)
                    nozzles.Add(AftEnd(aftMost.Solid, 1));
            }
            return nozzles;
        }

        // The solid's axis in the plan (SolidMeshes turns solids about their plan axis only), unit; +X when it has none.
        static (double X, double Y) Axis(ZoneSolid3D z)
        {
            double len = Math.Sqrt(z.AxisM.X * z.AxisM.X + z.AxisM.Y * z.AxisM.Y);
            return len > 0 ? (z.AxisM.X / len, z.AxisM.Y / len) : (1, 0);
        }

        static double AftEndX(ZoneSolid3D z, double ax, double ay) => z.CenterM.X - ax * z.LengthM / 2;

        /// <summary>The nozzle at the aft end (axis station 0) of <paramref name="z"/>, its lip <paramref name="widthShare"/> of the full size across.</summary>
        static EngineNozzle AftEnd(ZoneSolid3D z, double widthShare)
        {
            var (ax, ay) = Axis(z);
            double half = z.LengthM / 2;
            double radius = 0.25 * (z.WidthM + z.HeightM) * Math.Clamp(widthShare, 0, 1);
            return new EngineNozzle(z.CenterM.X - ax * half, z.CenterM.Y - ay * half, z.CenterM.Z, -ax, -ay, 0, radius);
        }
    }
}
