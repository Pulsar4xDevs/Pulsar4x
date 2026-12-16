using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The colony window's 3D layout view (<see cref="IColonySite3DView"/>), view only: the colony's site as the damage scene builds
    /// it (<see cref="ColonySite3DBuilder"/>), each installation piece a box on a patch of ground, in the designers' 3D view.
    /// Rebuilt when another colony is shown or its installations change.
    /// </summary>
    public sealed class ColonySite3DView
    {
        readonly Model3DView _view = new();
        ReplayModel3D? _model;
        (int ColonyId, int Installations)? _key;

        public void Display(Game? game, int colonyId, Vector2 size)
        {
            Entity? colony = null;
            foreach (var system in game?.Systems ?? Enumerable.Empty<StarSystem>())
                if (system.TryGetEntityById(colonyId, out var found))
                {
                    colony = found;
                    break;
                }
            if (colony == null || !colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            {
                ImGuiNET.ImGui.TextColored(Styles.DescriptiveColor, "The 3D view needs the game running here.");
                return;
            }
            var key = (colonyId, instances.BySlot.Count);
            bool reframe = _key?.ColonyId != colonyId;
            if (_model == null || _key != key)
            {
                _model = From(ColonySite3DBuilder.Build(colony));
                _key = key;
            }
            _view.Display("colony-3d", _model, size,
                FormattableString.Invariant($"Site {_model.LengthM:0} x {_model.BeamM:0} m, {_model.Modules.Count} pieces (east +X, north +Y)"), reframe);
        }

        /// <summary>The site as a model: a flat square of ground a little wider than the site, and each piece as its box.</summary>
        public static ReplayModel3D From(ColonySite3D site)
        {
            double half = 0.6 * Math.Max(Math.Max(site.LengthM, site.WidthM), 1);
            double cx = (site.MinX + site.MaxX) / 2, cy = (site.MinY + site.MaxY) / 2;
            var vertices = new List<Vec3d>
            {
                new(cx - half, cy - half, 0), new(cx + half, cy - half, 0), new(cx + half, cy + half, 0), new(cx - half, cy + half, 0),
            };
            var up = new Vec3d(0, 0, 1);
            var plates = new List<ReplayPlate3D>
            {
                new(0, 1, 2, up, "Ground", "Ground", false, 0, ColonySceneBuilder.RegolithMaterial, 0, 20, null, 0),
                new(0, 2, 3, up, "Ground", "Ground", false, 0, ColonySceneBuilder.RegolithMaterial, 0, 20, null, 0),
            };
            var modules = new List<ReplayModule3D>();
            foreach (var cell in site.Cells)
                foreach (var p in cell.Pieces)
                {
                    string units = cell.SlotIds.Count > 1 ? $" x{cell.SlotIds.Count}" : "";
                    modules.Add(new ReplayModule3D(p.SlotId, $"{cell.Name}{units} ({p.ZoneId}, {p.Rise})", cell.Kind, p.Min, p.Max, 100));
                }
            return new ReplayModel3D(vertices, plates, modules, 2 * half, 2 * half, Math.Max(site.TopM, 1));
        }
    }
}
