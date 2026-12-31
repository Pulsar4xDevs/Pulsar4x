using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Industry
{
    /// <summary>
    /// A faction can mark its own component and ship designs obsolete. An obsolete design is not
    /// started as new production; ships, stock and jobs already queued keep working. Once nothing
    /// uses an obsolete design any more it is deleted (<see cref="RemoveUnused"/>, run daily by
    /// <see cref="ObsoleteDesignProcessor"/>).
    /// See docs/plans/obsolete-designs.md.
    /// </summary>
    public static class ObsoleteDesigns
    {
        public const string Refusal = "That design is obsolete.";

        /// <summary>True for a component or ship design marked obsolete. Materials are never obsolete.</summary>
        public static bool IsObsolete(IConstructableDesign design)
            => design is ComponentDesign { IsObsolete: true } or ShipDesign { IsObsolete: true };

        /// <summary>
        /// True for the research project of a design marked obsolete before it was finished: it is not listed, queued or worked on
        /// until the design is brought back into use. Its progress is kept.
        /// </summary>
        public static bool ClosesResearch(Tech tech)
            => tech.Level < tech.MaxLevel && tech.Design is { IsObsolete: true };

        /// <summary>
        /// Takes the project of a design just marked obsolete out of every lab queue of the faction. As with any project taken off
        /// a queue, nothing is refunded and the progress stays on the project.
        /// </summary>
        internal static void DropResearch(Game game, Entity faction, ComponentDesign design)
        {
            if (string.IsNullOrEmpty(design.TechID) || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || !info.Data.Techs.TryGetValue(design.TechID, out var tech) || !ClosesResearch(tech))
                return;
            foreach (var manager in game.GlobalManagerDictionary.Values)
                foreach (var lab in manager.GetAllEntitiesWithDataBlob<ResearcherDB>())
                {
                    if (lab.FactionOwnerID != faction.Id)
                        continue;
                    if (!lab.TryGetDataBlob<ResearcherDB>(out var researcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
                    int queued = researcherDB.TechQueue.Count(id => id == design.TechID);
                    for (int i = 0; i < queued; i++)
                        game.OrderHandler.HandleOrder(RemoveTechFromQueueOrder.Create(lab, design.TechID));
                    if (queued > 0)
                        ResearchProcessor.PublishQueueChanged(lab);
                }
        }

        /// <summary>
        /// Deletes the faction's obsolete designs that nothing uses any more (Jon, 7 Dec 2026). Ship designs go first, so
        /// one removed in this pass frees its parts in the same pass.
        /// <para>An obsolete ship design is kept while a ship of it exists, or a job, finished hull, launch pad or launch
        /// queue entry names it (a build, a refit's target or a scrap).</para>
        /// <para>An obsolete component design is kept while any ship or missile design the faction still lists uses it, or a copy
        /// exists anywhere: installed on a ship or colony, stored or crated in any store or hold, held in a cargo
        /// transfer, or named by a job (its build, an input, a refit's part, a recycle), the installation queue, a
        /// bootstrap order, or a lab's research queue (its design tech).</para>
        /// A copy held by another faction counts when it is this faction's design object; a use by id counts when the
        /// holder belongs to this faction. Deterministic: designs are checked in id order. Returns the deleted ids.
        /// </summary>
        public static List<string> RemoveUnused(Game game, Entity faction, DateTime at)
        {
            var removed = new List<string>();
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return removed;
            var ships = info.ShipDesigns.Values.Where(d => d.IsObsolete).OrderBy(d => d.UniqueID, StringComparer.Ordinal).ToList();
            var parts = info.InternalComponentDesigns.Values.Where(d => d.IsObsolete).OrderBy(d => d.UniqueID, StringComparer.Ordinal).ToList();
            if (ships.Count == 0 && parts.Count == 0)
                return removed;

            var uses = Uses(game);
            foreach (var ship in ships)
            {
                if (InUse(uses, faction.Id, ship, ship.UniqueID))
                    continue;
                info.ShipDesigns.Remove(ship.UniqueID);
                if (info.IndustryDesigns.TryGetValue(ship.UniqueID, out var listed) && ReferenceEquals(listed, ship))
                    info.IndustryDesigns.Remove(ship.UniqueID);
                removed.Add(ship.UniqueID);
                Publish(faction, at, ship.Name);
            }

            // Every ship design still listed (current, or obsolete and still in use) keeps its parts.
            var inDesigns = new HashSet<string>(info.ShipDesigns.Values.Where(d => d.Components != null)
                .SelectMany(d => d.Components.Select(c => c.design.UniqueID)));
            // A missile design is built from its parts, by their ids.
            inDesigns.UnionWith(info.MissileDesigns.Values.Where(d => d.Components != null)
                .SelectMany(d => d.Components.Select(c => c.design.UniqueID)));
            foreach (var part in parts)
            {
                if (inDesigns.Contains(part.UniqueID) || InUse(uses, faction.Id, part, part.UniqueID)
                    || (!string.IsNullOrEmpty(part.TechID) && InUse(uses, faction.Id, null, part.TechID)))
                    continue;
                info.InternalComponentDesigns.Remove(part.UniqueID);
                if (info.IndustryDesigns.TryGetValue(part.UniqueID, out var listed) && ReferenceEquals(listed, part))
                    info.IndustryDesigns.Remove(part.UniqueID);
                info.Data.CargoGoods.Remove(part);
                info.Data.LockedCargoGoods.Remove(part);
                // Its own research project goes too: finishing it would register the design again.
                if (!string.IsNullOrEmpty(part.TechID))
                {
                    info.Data.Techs.Remove(part.TechID);
                    info.Data.LockedTechs.Remove(part.TechID);
                }
                removed.Add(part.UniqueID);
                // One that the player deleted is gone already, as far as they know.
                if (!part.IsDeleted)
                    Publish(faction, at, part.Name);
            }
            return removed;
        }

        /// <summary>
        /// Designs the game data no longer ships. A save may still list them: <see cref="AfterLoad"/> marks them obsolete,
        /// so they cannot be built again, while the copies already built keep working. The daily sweep then deletes each one
        /// once nothing uses it. The Regolith Mine went when regolith became a by-product of the other mines
        /// (docs/plans/regolith-byproduct.md, Jon's S1, 9 Dec 2026).
        /// </summary>
        public static readonly string[] RetiredDesignIds = { "default-design-regolith-mine" };

        /// <summary>
        /// Marks every <see cref="RetiredDesignIds"/> design a faction still lists obsolete. A faction that does not list
        /// it (a new game, or the sweep already deleted it) is left alone. Returns the number of designs marked.
        /// </summary>
        internal static int AfterLoad(Game game)
        {
            int marked = 0;
            foreach (var faction in game.Factions.Values.OrderBy(f => f.Id))
            {
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    continue;
                foreach (var id in RetiredDesignIds)
                {
                    if (!info.InternalComponentDesigns.TryGetValue(id, out var design) || design.IsObsolete)
                        continue;
                    design.IsObsolete = true;
                    marked++;
                }
            }
            return marked;
        }

        /// <summary>Runs <see cref="RemoveUnused"/> once a game day for every faction (the day is kept on the faction, so it is saved).</summary>
        internal static void DailySweep(Game game, DateTime at)
        {
            foreach (var faction in game.Factions.Values.OrderBy(f => f.Id))
            {
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    continue;
                if (info.LastObsoleteSweep.HasValue && info.LastObsoleteSweep.Value.Date >= at.Date)
                    continue;
                info.LastObsoleteSweep = at.Date;
                RemoveUnused(game, faction, at);
            }
        }

        static void Publish(Entity faction, DateTime at, string name)
            => faction.Manager.Game.Events.Publish(Event.Create(EventType.ObsoleteDesignRemoved, at,
                $"Obsolete design {name} removed: nothing uses it any more.", faction.Id));

        /// <summary>One thing that uses a design: the entity holding it, the design object when there is one, and the id it names.</summary>
        sealed record Use(Entity Holder, object? Design, string Id);

        /// <summary>A destroyed entity waits for the next pulse to leave its manager (IsValid false): it no longer counts.</summary>
        static bool InUse(ILookup<string, Use> uses, int factionId, object? design, string id)
            => uses[id].Any(u => u.Holder.IsValid
                && (u.Holder.FactionOwnerID == factionId || (design != null && ReferenceEquals(u.Design, design))));

        static ILookup<string, Use> Uses(Game game)
        {
            var uses = new List<Use>();
            foreach (var manager in game.GlobalManagerDictionary.Values)
            {
                foreach (var ship in manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                {
                    if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                    if (shipInfoDB.Design is { } design)
                        uses.Add(new Use(ship, design, design.UniqueID));
                }

                // A wreck keeps its dead ship's design and parts (docs/plans/wrecks-salvage-spec.md).
                foreach (var wreck in manager.GetAllEntitiesWithDataBlob<Pulsar4X.Salvage.WreckDB>())
                {
                    if (!wreck.TryGetDataBlob<Pulsar4X.Salvage.WreckDB>(out var db)) throw new KeyNotFoundException(nameof(Pulsar4X.Salvage.WreckDB));
                    if (db.Design != null)
                        uses.Add(new Use(wreck, db.Design, db.Design.UniqueID));
                    foreach (var part in db.Parts)
                        AddPart(uses, wreck, part.Design);
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<ComponentInstancesDB>())
                {
                    if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                    foreach (var instance in componentInstancesDB.AllComponents.Values)
                        AddPart(uses, entity, instance?.Design);
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<CargoStorageDB>())
                {
                    if (!entity.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                    foreach (var store in storage.TypeStores.Values)
                        foreach (var (id, cargo) in store.Cargoables)
                            if (store.CurrentStoreInUnits.TryGetValue(id, out var units) && units > 0)
                                AddCargo(uses, entity, cargo);
                    foreach (var transfer in storage.EscroItems)
                    {
                        foreach (var held in transfer.EscroHeldInPrimary.ToList())
                            AddCargo(uses, entity, held.item);
                        foreach (var held in transfer.EscroHeldInSecondary.ToList())
                            AddCargo(uses, entity, held.item);
                    }
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<IndustryAbilityDB>())
                {
                    if (!entity.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
                    foreach (var line in industryAbilityDB.ProductionLines.Values)
                    {
                        foreach (var job in line.Jobs)
                        {
                            AddId(uses, entity, job.ItemGuid);
                            if (job.ResourcesCosts != null)
                                foreach (var id in job.ResourcesCosts.Keys)
                                    AddId(uses, entity, id);
                            if (job.Refit is { } refit)
                            {
                                foreach (var id in refit.MountDesignIds)
                                    AddId(uses, entity, id);
                                AddId(uses, entity, refit.TargetDesignId);
                                foreach (var instance in refit.Mount.Concat(refit.Remove))
                                    AddPart(uses, entity, instance?.Design);
                            }
                            if (job.Recycle is { } recycle)
                                AddId(uses, entity, recycle.DesignId);
                        }
                        foreach (var hull in line.Hulls)
                            AddId(uses, entity, hull.DesignId);
                    }
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<LocalConstructionDB>())
                {
                    if (!entity.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
                    foreach (var job in localConstructionDB.BuildQueue)
                        AddPart(uses, entity, job.Design);
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<LaunchComplexDB>())
                {
                    if (!entity.TryGetDataBlob<LaunchComplexDB>(out var launch)) throw new KeyNotFoundException(nameof(LaunchComplexDB));
                    foreach (var pad in launch.Pads.Values)
                        AddId(uses, entity, pad.ShipDesignId);
                    foreach (var entry in launch.LaunchQueue)
                        AddId(uses, entity, entry.DesignId);
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<GoalsDB>())
                {
                    if (!entity.TryGetDataBlob<GoalsDB>(out var goals)) throw new KeyNotFoundException(nameof(GoalsDB));
                    foreach (var goal in new[] { goals.ActiveGoal, goals.GivenGoal })
                    {
                        if (goal == null)
                            continue;
                        foreach (var line in goal.BootstrapCrates.Concat(goal.BootstrapSiteBuilds))
                            AddId(uses, entity, line.DesignId);
                    }
                }

                foreach (var entity in manager.GetAllEntitiesWithDataBlob<ResearcherDB>())
                {
                    if (!entity.TryGetDataBlob<ResearcherDB>(out var researcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
                    foreach (var techId in researcherDB.TechQueue.ToList())
                        AddId(uses, entity, techId);
                }
            }
            return uses.ToLookup(u => u.Id, StringComparer.Ordinal);
        }

        static void AddId(List<Use> uses, Entity holder, string? id)
        {
            if (!string.IsNullOrEmpty(id))
                uses.Add(new Use(holder, null, id));
        }

        static void AddPart(List<Use> uses, Entity holder, ComponentDesign? design)
        {
            if (design != null && !string.IsNullOrEmpty(design.UniqueID))
                uses.Add(new Use(holder, design, design.UniqueID));
        }

        static void AddCargo(List<Use> uses, Entity holder, ICargoable? cargo)
        {
            if (cargo is ComponentDesign design)
                AddPart(uses, holder, design);
            else if (cargo is ComponentInstance instance)
                AddPart(uses, holder, instance.Design);
        }
    }

    /// <summary>
    /// The daily obsolete-design sweep (<see cref="ObsoleteDesigns.DailySweep"/>), at 12:00 after the day's industry,
    /// launches and installation work. Keyed on ComponentInstancesDB (ships and colonies with parts) only so the hotloop
    /// schedules it, one processor per datablob type; it sweeps every faction once a day, whichever system runs it first.
    /// </summary>
    public class ObsoleteDesignProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromHours(12);

        public Type GetParameterType => typeof(ComponentInstancesDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (entity.Manager?.Game is { } game)
                ObsoleteDesigns.DailySweep(game, entity.Manager.StarSysDateTime);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            if (manager.Game == null)
                return 0;
            ObsoleteDesigns.DailySweep(manager.Game, manager.StarSysDateTime);
            return 1;
        }
    }
}
