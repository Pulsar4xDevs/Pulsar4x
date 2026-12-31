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
        /// Founding a surface colony (<see cref="ColonyFactory"/>): a player's colony gets its saved layout at once, at founding or game start. Another
        /// faction's gets none yet: nobody sees it at the start, so it is made by <see cref="Ensure"/> the first time something uses it (a siege or
        /// assault, a ground strike, an impact, an upgrade, or a view of it), in that one step. Installations added or removed before then are
        /// placed when it is made.
        /// </summary>
        public static void Found(Entity colony)
        {
            if (colony.Manager is { } manager && manager.Game.IsHumanFaction(colony.FactionOwnerID))
                Ensure(colony);
        }

        /// <summary>
        /// The colony's saved layout, made when it is founded (<see cref="ColonyFactory"/>) for a player's colony, or on first use for another faction's:
        /// the terrain, the founding complexes, the roads, and a plot for every installation there is. Made now for a colony that has none. Null for
        /// an orbital station or a non-colony.
        /// </summary>
        public static ColonyLayoutDB? Ensure(Entity colony)
        {
            if (colony.TryGetDataBlob<ColonyLayoutDB>(out var existing))
                return existing;
            if (!colony.HasDataBlob<ColonyInfoDB>())
                return null;
            var terrain = ColonyTerrain.For(colony);
            if (terrain == null)
                return null;
            var layout = new ColonyLayoutDB(terrain);
            if (colony.Manager?.Game?.StartingGameData is { } data)
                ColonyComplexes.ReserveAtFounding(layout, data);
            ColonyPlacement.RerouteRegionalRoads(layout);
            foreach (var complex in layout.Complexes)
                ColonyPlacement.ConnectComplex(layout, complex);
            colony.SetDataBlob(layout);
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                foreach (var (_, list) in instances.ComponentsByDesign)
                    foreach (var instance in list.ToList())
                        Place(colony, layout, instance, true, out _);
            return layout;
        }

        /// <summary>The colony's saved layout; null when it has none.</summary>
        public static ColonyLayoutDB? Saved(Entity colony) => colony.TryGetDataBlob<ColonyLayoutDB>(out var layout) ? layout : null;

        /// <summary>An installation was added to a colony with a saved layout: its plot, as a built one.</summary>
        public static void Installed(Entity colony, ComponentInstance instance)
        {
            if (_held > 0 || !colony.TryGetDataBlob<ColonyLayoutDB>(out var layout))
                return;
            Place(colony, layout, instance, true, out _);
        }

        /// <summary>An installation was removed: its plot is freed, kept for a later facility that fits.</summary>
        public static void Removed(Entity colony, ComponentInstance instance)
        {
            if (_held > 0 || !colony.TryGetDataBlob<ColonyLayoutDB>(out var layout))
                return;
            ColonyComplexes.Remove(layout, instance.UniqueID);
            ColonyPlacement.Free(layout, instance.UniqueID);
        }

        /// <summary>
        /// The plot of one installation: the one it already holds (now built, if it was queued), else a member envelope of its complex, else one
        /// on the town's streets. Null, with the reason, when there is no room.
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
                    // Every member is on the road network: its complex through its gate, itself through a service way or a drive.
                    ColonyPlacement.ConnectComplex(layout, layout.Complexes.First(c => c.Id == plot.ComplexId));
                    ColonyPlacement.ConnectPlot(layout, plot);
                    return plot;
                }
                else if (reason != null)
                    return null;
            }
            return ColonyPlacement.PlaceStandalone(layout, instance.UniqueID, design.UniqueID, kind, footprint, built, out reason);
        }
    }
}
