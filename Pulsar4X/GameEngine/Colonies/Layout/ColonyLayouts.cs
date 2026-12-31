using System;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Keeps a surface colony's saved layout (<see cref="ColonyLayoutDB"/>) in step with its installations, inside the simulation. The layout is
    /// attached by <see cref="Ensure"/>: the terrain, then the founding complexes reserved before any facility, then the regional roads taken in
    /// and routed round them, then a plot for every installed copy in the order they were installed. From then on each installation gets its own
    /// plot when it is added (<see cref="Installed"/>) and frees it when removed (<see cref="Removed"/>). Orbital stations have no surface layout.
    /// </summary>
    public static class ColonyLayouts
    {
        [ThreadStatic] static int _held;

        /// <summary>
        /// While held, adding and removing installations leaves the layout alone: for a swap that passes a plot from one instance to another
        /// itself (<see cref="ColonyComplexes.Upgrade"/>).
        /// </summary>
        public static IDisposable Hold()
        {
            _held++;
            return new Release();
        }

        sealed class Release : IDisposable
        {
            bool _done;

            public void Dispose()
            {
                if (_done)
                    return;
                _done = true;
                _held--;
            }
        }

        /// <summary>
        /// Founding a surface colony attaches its layout as a pending stub (<see cref="ColonyLayoutDB.Pending"/>): the terrain, the founding
        /// complexes and the plots are made on first use, not here, so founding and game start do not generate the terrain map. A player's
        /// colony is made a little later in the simulation (<see cref="ColonyLayoutProcessor"/>), an hour apart, so the layout view has it;
        /// another faction's waits for its first siege, battle, strike or upgrade.
        /// </summary>
        public static void Found(Entity colony)
        {
            if (colony.HasDataBlob<ColonyLayoutDB>() || !colony.HasDataBlob<ColonyInfoDB>() || Pulsar4X.Ships.Stations.IsStation(colony))
                return;
            colony.SetDataBlob(new ColonyLayoutDB { Pending = true });
            if (colony.Manager is not { } manager || !manager.Game.IsHumanFaction(colony.FactionOwnerID))
                return;
            int waiting = manager.GetAllDataBlobsOfType<ColonyLayoutDB>().Count(l => l.Pending);
            manager.ManagerSubpulses.AddEntityInterupt(manager.StarSysDateTime.AddHours(waiting), nameof(ColonyLayoutProcessor), colony);
        }

        /// <summary>The colony's saved layout, made now if founding left it pending. Null when none is attached; attaches none.</summary>
        public static ColonyLayoutDB? Saved(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyLayoutDB>(out var layout))
                return null;
            return layout.Pending ? Ensure(colony) : layout;
        }

        /// <summary>The colony's saved layout if it is made; null when none is attached or founding's is still pending. Makes nothing.</summary>
        public static ColonyLayoutDB? Made(Entity colony)
            => colony.TryGetDataBlob<ColonyLayoutDB>(out var layout) && !layout.Pending ? layout : null;

        /// <summary>The colony's saved layout, attached (or made from its pending stub) and filled the first time it is asked for. Null for an orbital station or a non-colony.</summary>
        public static ColonyLayoutDB? Ensure(Entity colony)
        {
            colony.TryGetDataBlob<ColonyLayoutDB>(out var existing);
            if (existing is { Pending: false })
                return existing;
            if (!colony.HasDataBlob<ColonyInfoDB>())
                return null;
            var terrain = ColonyTerrain.For(colony);
            if (terrain == null)
                return null;
            var layout = existing ?? new ColonyLayoutDB();
            layout.Terrain = terrain;
            layout.Pending = false;
            if (colony.Manager?.Game?.StartingGameData is { } data)
                ColonyComplexes.ReserveAtFounding(layout, data);
            ColonyPlacement.RerouteRegionalRoads(layout);
            foreach (var complex in layout.Complexes.Where(c => c.Founding))
                ColonyPlacement.ConnectComplex(layout, complex);
            if (existing == null)
                colony.SetDataBlob(layout);
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                foreach (var (_, list) in instances.ComponentsByDesign)
                    foreach (var instance in list.ToList())
                        Place(colony, layout, instance, true, out _);
            return layout;
        }

        /// <summary>An installation was added to a colony with a saved layout: its plot, as a built one.</summary>
        public static void Installed(Entity colony, ComponentInstance instance)
        {
            // A pending layout places every installation when it is made.
            if (_held > 0 || !colony.TryGetDataBlob<ColonyLayoutDB>(out var layout) || layout.Pending)
                return;
            Place(colony, layout, instance, true, out _);
        }

        /// <summary>An installation was removed: its plot is freed, kept for a later facility that fits.</summary>
        public static void Removed(Entity colony, ComponentInstance instance)
        {
            if (_held > 0 || !colony.TryGetDataBlob<ColonyLayoutDB>(out var layout) || layout.Pending)
                return;
            ColonyComplexes.Remove(layout, instance.UniqueID);
            ColonyPlacement.Free(layout, instance.UniqueID);
        }

        /// <summary>
        /// The plot of one installation: the one it already holds (now built, if it was queued), else a member envelope of its complex, else a
        /// standalone lot by the terrain. Null, with the reason, when there is no room.
        /// </summary>
        public static ColonyPlot? Place(Entity colony, ColonyLayoutDB layout, ComponentInstance instance, bool built, out string? reason)
        {
            reason = null;
            var held = layout.Plots.FirstOrDefault(p => p.InstallationId == instance.UniqueID);
            if (held != null)
            {
                if (built && held.Status != PlotStatus.Built)
                {
                    held.Status = PlotStatus.Built;
                    layout.LayoutRevision++;
                }
                return held;
            }
            var data = colony.Manager?.Game?.StartingGameData;
            var design = instance.Design;
            var shape = FacilityFootprints.ShapeOf(design, data);
            var footprint = FacilityFootprints.Of(design, data);
            string kind = FacilityFootprints.KindOf(design, shape);
            // A mine of the seabed layer stands offshore, the one exception to keeping off water.
            if (design.TryGetAttribute<Pulsar4X.Industry.MineResourcesAtbDB>(out var mine) && mine.Layer == Pulsar4X.GeoSurveys.GeoSurveyLevels.LayerSeabed)
                kind = ColonyPlacement.OffshoreKind;
            ColonyPlot? plot = null;
            if (data != null)
            {
                int complexes = layout.Complexes.Count;
                plot = ColonyComplexes.Claim(layout, data, instance.UniqueID, design.UniqueID, design.TemplateID ?? "", kind, footprint, built, out reason);
                if (layout.Complexes.Count != complexes)
                    ColonyPlacement.RerouteRegionalRoads(layout);
                if (plot != null)
                {
                    // Every member is on the road network: its complex through its gate, itself through its lane or a drive. A further complex
                    // that cannot be joined to the network is given up, and its member stands alone.
                    var complex = layout.Complexes.First(c => c.Id == plot.ComplexId);
                    if (ColonyPlacement.ConnectComplex(layout, complex) || complex.Founding)
                    {
                        ColonyPlacement.ConnectPlot(layout, plot);
                        return plot;
                    }
                    ColonyComplexes.Remove(layout, instance.UniqueID);
                    plot = null;
                }
                else if (reason != null)
                    return null;
            }
            long seed = (colony.Manager?.Game?.Settings?.MasterSeed ?? 0) * 1_000_003L + colony.Id;
            return ColonyPlacement.PlaceStandalone(layout, instance.UniqueID, design.UniqueID, kind, footprint, built, seed, out reason);
        }
    }

    /// <summary>Makes a player colony's pending layout, as <see cref="ColonyLayouts.Found"/> set it to.</summary>
    public class ColonyLayoutProcessor : Pulsar4X.Interfaces.IInstanceProcessor
    {
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if (entity.IsValid)
                ColonyLayouts.Saved(entity);
        }
    }
}
