using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Interfaces;
using Pulsar4X.Factions;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using System.IO;
using Pulsar4X.Messaging;
using Pulsar4X.People;
using Pulsar4X.Names;
using Pulsar4X.Api;

namespace Pulsar4X.Technology
{
    /// <summary>
    /// See also the Installation Processors for DoResearch
    /// </summary>
    public class ResearchProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromHours(0.5);

        public Type GetParameterType => typeof(ResearcherDB);

        private Game _game;

        public void Init(Game game)
        {
            _game = game;
            game.Events.Subscribe(EventType.TechnologyQueued, OnTechnologyChanged);
            game.Events.Subscribe(EventType.TechnologyRemovedFromQueue, OnTechnologyChanged);
            game.Events.Subscribe(EventType.TechnologyMovedInQueue, OnTechnologyChanged);
            game.Events.Subscribe(EventType.TechnologyFundingChanged, OnTechnologyChanged);
            game.Events.Subscribe(EventType.TechnologyLabScientistAssigned, OnTechnologyChanged);
            game.Events.Subscribe(EventType.TechnologyLabScientistUnassigned, OnTechnologyChanged);
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            DoResearch(entity);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var entitysWithResearch = manager.GetAllEntitiesWithDataBlob<ResearcherDB>();
            foreach(var entity in entitysWithResearch)
            {
                ProcessEntity(entity, deltaSeconds);
            }

            return entitysWithResearch.Count;
        }

        /// <summary>
        /// adds research points to a scientists project.
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="factionAbilities"></param>
        /// <param name="factionTechs"></param>
        internal void DoResearch(Entity entity) => DoResearch(entity, entity.Manager.StarSysDateTime);

        /// <summary><see cref="DoResearch(Entity)"/> as of <paramref name="at"/> (the date the day's cost accrues to).</summary>
        internal void DoResearch(Entity entity, DateTime at)
        {
            Entity faction = entity.Manager.Game.Factions[entity.FactionOwnerID];

            if(!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB))
                return;

            FactionDataStore factionDataStore = factionInfoDB.Data;

            // Bill last month's wages and research on the first run of a new month, even for an idle lab.
            Pulsar4X.Factions.FactionSpending.SettleMonth(factionInfoDB, at, entity.Manager?.Game, entity.FactionOwnerID);

            // If unable to get the db return
            if(!entity.TryGetDataBlob<ResearcherDB>(out var researcherDB))
                return;

            // Check if queue is empty
            if(!researcherDB.TechQueue.TryPeek(out var techId))
                return;

            // Make sure that the tech is researchable (a locked or unknown id is dropped, never looked up)
            if(!factionDataStore.Techs.TryGetValue(techId, out var tech) || !factionDataStore.IsResearchable(tech.UniqueID))
            {
                // If it isn't, dequeue the tech and return
                researcherDB.TechQueue.TryDequeue(out var result);
                PublishQueueChanged(entity);
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshLab(entity, onlyIfIdleStateChanged: true);
                return;
            }

            // The day's points, including a brownout or short staffing (research is the last power tier, so labs
            // slow first in a shortage). The whole number is applied today; the fraction is kept on the lab and
            // added tomorrow, so a lab at 54% does not lose a point every few days to truncation.
            // The lab and scientist percentages multiply here, as doubles, so +10% of 5 RP is 0.5 RP, not 0.
            double rawPoints = researcherDB.PointsPerDay.GetValue() * researcherDB.PointBonusMultiplier()
                * ResearchPowerEfficiency(entity, researcherDB);
            if (rawPoints <= 0)
                return;

            var cost = researcherDB.CostPerDay.GetValue();

            // Monthly billing: the lab's day is added to this month's research bill, billed on the 1st. It only runs
            // when funds less what the faction already owes this month cover today's cost (and, crew plan phase 5,
            // the player is not in debt); a lab that can't pay gets no points today (and keeps yesterday's carry).
            if(!Pulsar4X.Factions.FactionSpending.TryAccrueResearch(entity.Manager.Game, entity.FactionOwnerID, factionInfoDB, at, cost))
                return;

            // Instruments are spent only on a day the lab really ran (paid for and powered).
            rawPoints *= LabInstruments.UseDay(entity, researcherDB, factionInfoDB);
            double total = rawPoints + researcherDB.ResearchPointCarry;
            int pointsToAdd = (int)total;   // the whole points; always >= 0 here
            researcherDB.ResearchPointCarry = total - pointsToAdd;

            // Apply the research points
            int currentLvl = tech.Level;
            if (pointsToAdd > 0)
                factionDataStore.AddTechPoints(tech, pointsToAdd);

            // If the tech level increased the tech research completed
            if (tech.Level > currentLvl)
            {
                if (tech.Unlocks != null && tech.Unlocks.TryGetValue(tech.Level, out var unlocked))
                {
                    var game = entity.Manager?.Game ?? _game;
                    // An unlocked recipe (carbon fibre) is something the lines can make now, as a start's recipes are.
                    foreach (var id in unlocked)
                        if (factionDataStore.CargoGoods.GetAny(id) is Pulsar4X.Industry.ProcessedMaterial { IndustryTypeID.Length: > 0 } recipe)
                            RegisterConstructableDesign(factionInfoDB, recipe);
                    Pulsar4X.Factions.NpcCatalogDesigns.AfterTechLevelUp(game, factionInfoDB, unlocked);
                    // Ship survey scanners: the player is not an AutoHires NPC, so AfterTechLevelUp
                    // would leave Early Tech without a Crust Surveyor design after researching the tech.
                    Pulsar4X.Factions.NpcCatalogDesigns.GrantCatalogDesignsFor(game, factionInfoDB,
                        unlocked.Where(id => id == CoreIds.CrustSurveyor || id == CoreIds.GeoSurveyor
                            || Pulsar4X.Colonies.FarmKinds.GrantedTemplates.Contains(id)));
                }

                // Remove the current tech from the queue
                if(!researcherDB.TechQueue.TryDequeue(out var result))
                    throw new Exception("Unable to dequeue from tech queue");

                if (tech.Faction != null && tech.Design != null && tech.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                    RegisterConstructableDesign(factionInfo, tech.Design);

                // Re-evaluate pending user-space profile designs whenever a tech or component design finishes researching.
                Pulsar4X.Factions.FactionProfileLibrary.EvaluateUnlocks(entity.Manager?.Game ?? _game, entity.FactionOwnerID);

                // Crew plan phase 4: life support efficiency applies at once to the whole fleet.
                if (tech.UniqueID == Pulsar4X.Ships.CrewTech.LifeSupportEfficiency)
                    Pulsar4X.Ships.ShipCrew.RefreshFactionLifeSupport(entity.Manager.Game, entity.FactionOwnerID);

                // Layer mining techs are runtime accessibility bonuses on their own layer, and the mineral group
                // techs runtime rate multipliers on their minerals; existing colonies pick the new bonus up on
                // level-up without a redesign.
                if (tech.UniqueID == Pulsar4X.Industry.MiningHelper.CrustMiningTechId
                    || tech.UniqueID == Pulsar4X.Industry.MiningHelper.MantleMiningTechId
                    || tech.UniqueID == Pulsar4X.Industry.MiningHelper.SeabedMiningTechId
                    || Pulsar4X.Industry.MiningHelper.MineralGroups.ContainsKey(tech.UniqueID))
                    Pulsar4X.Industry.MiningHelper.RefreshFactionMiningRates(entity.Manager?.Game ?? _game, entity.FactionOwnerID);

                // if (cycleProject)
                //     scientist.ProjectQueue.Add((project.UniqueID, true));

                // Publish an event for research completion
                (entity.Manager.Game ?? _game).Events.Publish(
                    Event.Create(
                        EventType.ResearchCompleted,
                        entity.StarSysDateTime,
                        $"{tech.Name} research completed!",
                        entity.FactionOwnerID,
                        entity.Manager.ManagerID,
                        entity.Id));

                PublishQueueChanged(entity);
                // The queue ran dry: the lab goes idle.
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshLab(entity, onlyIfIdleStateChanged: true);
            }
        }

        /// <summary>The research tier's power share at the lab's colony; 1 with no grid.</summary>
        internal static double ResearchPowerEfficiency(Entity lab, ResearcherDB researcherDB)
        {
            if (lab.Manager == null || !lab.Manager.TryGetEntityById(researcherDB.LocationId, out var colony))
                return 1;
            return Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.Research)
                // Multi-faction phase 5: and at the Research staffing tier's share (1 when fully staffed).
                * Pulsar4X.Colonies.Workforce.Share(colony, Pulsar4X.Colonies.StaffTier.Research)
                * Pulsar4X.Colonies.ColonyNeeds.OutputFactor(colony);
        }

        // The dequeue mutates the lab in place (no DataBlob add/remove), so signal the change
        // explicitly for any observers (e.g. the API layer).
        internal static void PublishQueueChanged(Entity lab)
        {
            _ = lab.Manager.Game.Messages.Publish(Message.Create(
                MessageTypes.EntityChanged,
                entityId: lab.Id,
                systemId: lab.Manager.ManagerID,
                factionId: lab.FactionOwnerID));
        }

        private void OnTechnologyChanged(Event e)
        {
            // Recalculate the stats of the researchDB
            var system = _game.Systems.Find(s => s.ManagerID.Equals(e.SystemId));

            if(system == null)
                return;

            if(e.EntityId == null || e.FactionId == null)
                return;

            if(!system.TryGetEntityById((int)e.EntityId, out var labEntity))
                return;

            if(!labEntity.TryGetDataBlob<ResearcherDB>(out var researcherDB))
                return;

            // Try to find the tech at the front of the queue
            Tech? tech = null;
            if(researcherDB.TechQueue.TryPeek(out var techId))
            {
                if(_game.Factions[(int)e.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB))
                {
                    factionInfoDB.Data.Techs.TryGetValue(techId, out tech);
                }
            }

            Entity? scientist = null;
            if(researcherDB.ScientistId >= 0)
            {
                if(system.TryGetGlobalEntityById(researcherDB.ScientistId, out var scientistEntity))
                {
                    scientist = scientistEntity;
                }
            }

            RefreshCostModifiers(researcherDB);
            RefreshPointModifiers(researcherDB, tech, scientist);
        }

        public static void RefreshCostModifiers(ResearcherDB researcherDB)
        {
            // TODO: Add bonuses for corporation administration

            // Remove any previous cost modifier
            researcherDB.CostPerDay.RemoveModifier(researcherDB.FundingCostModifierId);

            researcherDB.FundingCostModifierId = "funding-cost-modifier";

            decimal fundingModifier = GetFundingCostModifier(researcherDB.FundingLevel);

            if(fundingModifier != 1)
            {
                // Add new modifier
                researcherDB.CostPerDay.AddModifier(
                    new Modifier<decimal>(
                        researcherDB.FundingCostModifierId,
                        "Funding Cost Modifier",
                        fundingModifier,
                        (current, multiplier) => current * multiplier,
                        1.0f
                    )
                );
            }
        }

        public static decimal GetFundingCostModifier(byte level)
        {
            return level switch
            {
                0 => 0,
                1 => 1,
                2 => 3,
                3 => 7,
                4 => 13,
                5 => 22,
                _ => throw new InvalidDataException("Unable to determine funding modifier")
            };
        }

        public static int GetFundingPointModifier(byte level)
        {
            return level switch
            {
                0 => 0,
                1 => 1,
                2 => 2,
                3 => 3,
                4 => 4,
                5 => 5,
                _ => throw new InvalidDataException("Unable to determine funding modifier")
            };
        }

        public static void RefreshPointModifiers(ResearcherDB researcherDB, Tech? currentTech, Entity? scientist)
        {
            // clear all modifiers, this may not be the best way to handle this?
            researcherDB.PointsPerDay.ClearAllModifiers();


            researcherDB.FundingPointModifierId = "funding-point-modifier";

            // Add new modifier
            int fundingMultiplier = GetFundingPointModifier(researcherDB.FundingLevel);

            if(fundingMultiplier != 1)
            {
                researcherDB.PointsPerDay.AddModifier(
                    new Modifier<int>(
                        researcherDB.FundingPointModifierId,
                        $"Funding Modifier",
                        fundingMultiplier,
                        (current, multiplier) => current * multiplier,
                        1.0f
                    )
                );
            }

            // Percentage bonuses are not int modifiers (at 5 RP, +10% rounded to nothing); DoResearch applies them.
            researcherDB.PointBonuses.Clear();

            if(currentTech != null)
            {
                // Apply any category bonuses
                foreach(var (category, bonus) in researcherDB.BonusCategories)
                {
                    // Make sure the categories match
                    if(!currentTech.Category.Equals(category))
                        continue;

                    string categoryName = category;
                    if (researcherDB.OwningEntity?.Manager?.Game?.StartingGameData.TechCategories.TryGetValue(category, out var blueprint) == true)
                        categoryName = blueprint.Name;
                    AddPointBonus(researcherDB, $"{bonus * 100}% {categoryName} Category Bonus", bonus);
                }
            }

            if(scientist != null && currentTech != null)
            {
                // Apply any scientist bonuses
                if(scientist.TryGetDataBlob<BonusesDB>(out var bonusesDB))
                {
                    var name = scientist.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB.DefaultName : "Unknown Scientist";

                    foreach(var bonus in bonusesDB.Bonuses)
                    {
                        // Make sure the categories match
                        if(!currentTech.Category.Equals(bonus.FilterId))
                            continue;

                        if(bonus.Type == BonusType.Number)
                        {
                            // Add in the modifier as a flat increase
                            researcherDB.PointsPerDay.AddModifier(
                                new Modifier<int>(
                                    bonus.Name,
                                    $"{bonus.Value} {name} {bonus.Name}",
                                    (int)bonus.Value,
                                    (current, multiplier) => current + multiplier,
                                    3.0f
                                )
                            );
                        }
                        else if(bonus.Type == BonusType.Perentage)
                        {
                            AddPointBonus(researcherDB, $"{bonus.Value * 100}% from {name}", bonus.Value);
                        }
                    }
                }
            }
        }

        // Two bonuses with the same shown name compound into one entry.
        static void AddPointBonus(ResearcherDB researcherDB, string name, double bonus)
        {
            if (researcherDB.PointBonuses.TryGetValue(name, out var existing))
                bonus = (1 + existing) * (1 + bonus) - 1;
            researcherDB.PointBonuses[name] = bonus;
        }

        /// <summary>
        /// assigns more labs to a given scientist
        /// will not assign more than scientists MaxLabs
        /// </summary>
        /// <param name="scientist"></param>
        /// <param name="labs"></param>
        public static void AssignLabs(Scientist scientist, byte labs)
        {
            //TODO: ensure that the labs are availible to assign.
            scientist.AssignedLabs = Math.Min(scientist.MaxLabs, labs);
        }

        public static void AddLabs(Scientist scientist, int labs)
        {
            //TODO: ensure that the labs are availible to assign.
            byte numlabs = (byte)(scientist.AssignedLabs + labs);
            AssignLabs(scientist, numlabs);
        }



        /// <summary>
        /// adds a tech to a scientists research queue.
        /// </summary>
        /// <param name="scientist"></param>
        /// <param name="techID"></param>
        public static void AssignProject(Scientist scientist, string techID)
        {
            //TODO: check valid research, scientist etc for the empire.
            //TechSD project = _game.StaticData.Techs[techID];
            scientist.ProjectQueue.Add((techID, false));
        }

        public static void AssignTech(ResearcherDB researcherDB, string techId)
        {
            researcherDB.TechQueue.Enqueue(techId);
        }

        /// <summary>
        /// File a constructable under its own id. Research completion used to use the tech id,
        /// which is not the id the factory list queues.
        /// </summary>
        internal static void RegisterConstructableDesign(FactionInfoDB factionInfo, IConstructableDesign design)
        {
            if (string.IsNullOrEmpty(design.UniqueID))
                return;

            var stale = new List<string>();
            foreach (var pair in factionInfo.IndustryDesigns)
            {
                if (pair.Key == design.UniqueID)
                    continue;
                if (pair.Value.UniqueID == design.UniqueID)
                    stale.Add(pair.Key);
            }
            foreach (var key in stale)
                factionInfo.IndustryDesigns.Remove(key);

            factionInfo.IndustryDesigns[design.UniqueID] = design;
        }
    }
}
