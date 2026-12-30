using System;
using GameEngine.Engine.Orders;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.Extensions;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Engine;
using GameEngine.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.People;
using Pulsar4X.Api;

namespace Pulsar4X.Industry
{
    public static class IndustryTools
    {
        public const string ShipAssemblyIndustryType = CoreIds.ShipAssembly;

        public static bool IsShipyardLine(IndustryAbilityDB.ProductionLine line)
            => line?.IndustryTypeRates != null && line.IndustryTypeRates.ContainsKey(ShipAssemblyIndustryType);

        static bool FoodWaits(Entity colony, IConstructableDesign design, IndustryJob job)
        {
            job.WaitReason = Pulsar4X.Colonies.CivilianTiers.MixBlock(colony, design, job);
            if (job.WaitReason == "")
                return false;
            job.Status = IndustryJobStatus.MissingResources;
            return true;
        }

        /// <summary>
        /// Shipyards build only ships. Component, material, and installation jobs belong on a factory.
        /// </summary>
        public static bool LineAccepts(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        {
            // A material no line makes on its own (oxygen comes from electrolysis) has no industry type.
            if (line == null || design == null || line.IndustryTypeRates == null || string.IsNullOrEmpty(design.IndustryTypeID))
                return false;
            if (design is ShipRefitDesign)
                return IsShipyardLine(line);
            if (design is RecycleDesign)
                // A ship is taken apart in a slip, anything else on a factory line that builds its type.
                return line.IndustryTypeRates.ContainsKey(design.IndustryTypeID)
                    && IsShipyardLine(line) == (design.IndustryTypeID == ShipAssemblyIndustryType);
            if (!line.IndustryTypeRates.ContainsKey(design.IndustryTypeID))
                return false;
            if (IsShipyardLine(line) && design is not ShipDesign)
                return false;
            return Sectors.TakesZeroG(line, Sectors.ZeroGOf(design));
        }

        public static string RejectionReason(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        {
            if (IsShipyardLine(line) && design is not ShipDesign)
                return "Shipyards build only ships.";
            if (Sectors.ZeroGOf(design) == Sectors.ZeroGRequired && !Sectors.IsZeroGLine(line))
                return "Only a zero-G line in orbit makes that.";
            if (!Sectors.TakesZeroG(line, Sectors.ZeroGOf(design)))
                return "A zero-G line runs only recipes that gain from weightlessness.";
            return "This line cannot build that design.";
        }

        public static void AddJob(Entity industryEntity, string plineID, IndustryJob job)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            AddJob(industryDB, plineID, job);
        }

        public static void AddJob(IndustryAbilityDB industryDB, string plineID, IndustryJob job)
        {
            lock(industryDB.ProductionLines[plineID])
            {
                var pline = industryDB.ProductionLines[plineID];
                pline.Jobs.Add(job);
            }
            // A new job can become a line's head job: its draw counts from now, not tomorrow.
            Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(industryDB.OwningEntity);
        }

        public static void ChangeJobPriority(Entity industryEntity, string prodLine, string jobID, int delta)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            var jobList = industryDB.ProductionLines[prodLine].Jobs;
            //first check that the job does still exsist in the list.
            var job = jobList.Find((obj) => obj.JobID == jobID);
            if (job != null)
            {
                var currentIndex = jobList.IndexOf(job);
                var newIndex = currentIndex + delta;
                if (newIndex <= 0)
                {
                    jobList.RemoveAt(currentIndex);
                    jobList.Insert(0, job);
                }
                else if (newIndex >= jobList.Count - 1)
                {
                    jobList.RemoveAt(currentIndex);
                    jobList.Add(job);
                }
                else
                {
                    jobList.RemoveAt(currentIndex);
                    jobList.Insert(newIndex, job);
                }
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(industryEntity);
            }
        }

        public static void EditExsistingJob(Entity industryEntity, string prodLine, string jobID, bool RepeatJob = false, ushort NumberOrderd = 1, bool autoInstall = false)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            var jobList = industryDB.ProductionLines[prodLine].Jobs;
            //first check that the job does still exsist in the list.
            var job = jobList.Find((obj) => obj.JobID == jobID);
            if (job != null)
            {
                job.Auto = RepeatJob;
                job.NumberOrdered = NumberOrderd;
                job.StockRuleCargoId = null; // the player's job now: clearing the rule leaves it

                // A new quantity at or below what is already built would leave the batch never finishing (the count only
                // ever meets the quantity exactly), so a repeat job would stop building for good. The batch is done
                // instead: a repeat job starts a new batch of the new size (an item part-built carries over); a one-shot
                // job is finished and leaves the line, or finishes the part-built item first.
                if (job.NumberCompleted >= job.NumberOrdered)
                {
                    bool partBuilt = job.ProductionPointsLeft < job.ProductionPointsCost
                        || job.ResourcesRequiredRemaining.Values.Sum() < job.ResourcesCosts.Values.Sum();
                    if (job.Auto)
                        job.NumberCompleted = 0;
                    else if (partBuilt)
                        job.NumberOrdered = (ushort)(job.NumberCompleted + 1);
                    else
                    {
                        jobList.Remove(job);
                        Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(industryEntity);
                        return;
                    }
                }

                Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(industryEntity);

                /*if (job is ConstructJob)
                {
                    var cj = (ConstructJob)job;
                    cj.InstallOn = industryEntity;
                }*/

            }
        }

        public static void CancelExsistingJob(Entity industryEntity, string prodLine, string jobID)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            var jobList = industryDB.ProductionLines[prodLine].Jobs;
            //first check that the job does still exsist in the list.
            var job = jobList.Find((obj) => obj.JobID == jobID);
            if (job != null)
            {
                jobList.Remove(job);
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(industryEntity);
            }
        }

        internal static void ConstructStuff(Entity industryEntity)
        {
            if(!industryEntity.TryGetDataBlob<CargoStorageDB>(out var stockpile))
            {
                throw new Exception("Tried to ConstructStuff on an entity with no CargoStorageDB");
            }

            if(!industryEntity.Manager.Game.Factions.ContainsKey(industryEntity.FactionOwnerID))
            {
                throw new Exception("Unable to find the faction entity");
            }
            var faction = industryEntity.Manager.Game.Factions[industryEntity.FactionOwnerID];

            if(!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
            {
                throw new Exception("Unable to find FactionInfoDB");
            }

            if(!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB))
            {
                throw new Exception("Unable to find IndustryAbilityDB");
            }

            // Crew plan phase 5: no industry points are spent while the player's balance is negative.
            if (Pulsar4X.Factions.FactionSpending.IsBlocked(industryEntity.Manager.Game, industryEntity.FactionOwnerID))
                return;

            // Infrastructure is the limiting factor on a colony's output: when the colony's
            // buildings exceed its infrastructure capacity, every production rate is scaled down.
            double infraEfficiency = InfrastructureProcessor.GetEfficiency(industryEntity);
            // Power: industry runs at its tier's share of demand (1 with no grid or no shortage).
            double powerEfficiency = Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(industryEntity, Pulsar4X.Energy.PowerTier.Industry)
                // Multi-faction phase 5: and at the Industry staffing tier's share (1 when fully staffed).
                * Pulsar4X.Colonies.Workforce.Share(industryEntity, Pulsar4X.Colonies.StaffTier.Industry)
                // Multi-faction phase 7a: × 0.9 below satisfaction 20, × 1.05 above 80.
                * Pulsar4X.Colonies.ColonyNeeds.OutputFactor(industryEntity);
            // A station's lines are run by its own crew (1 on a colony, whose staff are counted above).
            double crewEfficiency = Pulsar4X.Ships.ShipCrew.WorkRate(industryEntity);
            // What the lines draw now; if a job finishes or stalls today, demand is refreshed at the end.
            string drawBefore = Pulsar4X.Energy.ColonyPowerProcessor.ProductionDrawKey(industryDB);
            int queuedBefore = industryEntity.TryGetDataBlob<LocalConstructionDB>(out var siteQueue) ? siteQueue.BuildQueue.Count : 0;
            // Ship-refit points are one pool a day for the colony's shipyard lines, spent in line and job order.
            long refitPool = siteQueue == null ? 0
                : (long)Math.Floor(siteQueue.RefitPointsPerDay * infraEfficiency * powerEfficiency * crewEfficiency + 1e-9);

            foreach (var (prodLineID, prodLine) in industryDB.ProductionLines.ToArray())
            {
                var industryPointsRemaining = new Dictionary<string, int>();
                foreach (var rate in prodLine.IndustryTypeRates)
                    industryPointsRemaining[rate.Key] = (int)(rate.Value * infraEfficiency * powerEfficiency * crewEfficiency);

                // Build energy: each point spends its job's kWh per point. A line draws at most its
                // facility's nameplate for the day (scaled by the power share), so a recipe hungrier
                // than the nameplate runs slower instead of drawing more.
                double energyBudget = LineEnergyBudget_kWh(industryEntity, prodLineID, powerEfficiency);
                // Industrial Energy Efficiency scales every point's kWh (1 at level 0).
                double energyFactor = Pulsar4X.Energy.EnergyTech.IndustrialEnergyFactor(factionInfo.Data);
                double energyUsed = 0;
                double fuelUsed = 0;
                // Repeat-job efficiency (plan v2 item 7): a pass with no work on the line costs it practice.
                bool worked = false;

                foreach(var batchJob in prodLine.Jobs.ToArray())
                {
                    if (batchJob.Refit != null)
                    {
                        AdvanceRefit(industryEntity, stockpile, prodLine, batchJob, ref refitPool);
                        continue;
                    }
                    if (batchJob.Recycle != null)
                    {
                        Recycling.Advance(industryEntity, stockpile, prodLine, batchJob, industryPointsRemaining);
                        continue;
                    }

                    IConstructableDesign designInfo = factionInfo.IndustryDesigns[batchJob.ItemGuid];
                    float industryPointsToUse = industryPointsRemaining[designInfo.IndustryTypeID];// * productionPercentage;
                    // Specialists (plan §4.4): a line's point does this many job points, at this share of the energy.
                    // A practised recipe (plan v2 item 7) does more job points again, at the same energy per job point.
                    double sector = Sectors.PointFactor(prodLine, designInfo) * RepeatEfficiency.Factor(prodLine, designInfo);
                    double sectorEnergy = Sectors.EnergyFactor(prodLine, designInfo);

                    if(batchJob.Status != IndustryJobStatus.Completed)
                    {
                        batchJob.Status = IndustryJobStatus.Queued;
                    }

                    // A sifting job on a body with nothing in its crust to return waits, and takes no regolith (regolith answer 7).
                    if (Sifting.IsSifting(designInfo))
                    {
                        batchJob.WaitReason = Sifting.CanSift(industryEntity, (ProcessedMaterial)designInfo) ? "" : Sifting.NoDeposits;
                        if (batchJob.WaitReason != "")
                        {
                            batchJob.Status = IndustryJobStatus.MissingResources;
                            continue;
                        }
                    }

                    bool foodJob = Pulsar4X.Colonies.CivilianTiers.IsFood(designInfo as ICargoable);
                    if (foodJob && FoodWaits(industryEntity, designInfo, batchJob))
                        continue;

                    if(industryPointsToUse < 1) continue;

                    //total number of resources requred for a single job in this batch
                    var resourceSum = batchJob.ResourcesCosts?.Sum(item => item.Value) ?? 0;
                    //how many construction points each resourcepoint is worth.
                    // A job whose design costs no resources (an old design, or one whose costs all cut to 0) is not
                    // held up by inputs: it builds on industry points alone instead of crashing the time step.
                    float pointPerResource = resourceSum > 0 ? (float)designInfo.IndustryPointCosts / (float)resourceSum : 0;

                    while (
                        batchJob.NumberCompleted < batchJob.NumberOrdered &&
                        industryPointsToUse >= 1)
                    {
                        //gather availible resorces for this job.
                        //right now we take all the resources we can, for an individual item in the batch: a job starts
                        //at once and takes its inputs as they arrive.
                        //even if we're taking more than we can use in this turn, we're using/storing it.
                        // A food tier waits while its ingredients hold too few kinds of food, and takes none of them.
                        if (foodJob && FoodWaits(industryEntity, designInfo, batchJob))
                            break;

                        IDictionary<string, long> resourceCosts = batchJob.ResourcesRequiredRemaining;

                        var totalResourceReq = resourceCosts.Sum(item => item.Value);

                        // A scrap recipe keeps the blend of what it takes, as it takes it (not the pile's blend at the end).
                        var blendTake = ScrapRecycling.BeforeTake(industryEntity, stockpile, designInfo, resourceCosts);

                        //Note: this is editing batchjob.ResourcesRequired variable (as ref resourceCosts).
                        var foodTake = Pulsar4X.Colonies.CivilianTiers.BeforeTake(industryEntity, stockpile, designInfo, resourceCosts);
                        ConsumeResources(stockpile, ref resourceCosts);
                        ScrapRecycling.AfterTake(batchJob, blendTake, resourceCosts);
                        Pulsar4X.Colonies.CivilianTiers.AfterTake(batchJob, foodTake, resourceCosts);
                        //we calculate the difference between the design resources and the amount of resources we've squirreled away.

                        // this is the total of the resources that we don't have access to for this item.
                        var totalResourceStillReq = resourceCosts.Sum(item => item.Value);

                        // this is the total resources that can be used on this item.
                        var totalResourcesUsed = totalResourceReq - totalResourceStillReq;
                        // the industry Points equivelent of total used resources.
                        var totalIPEquvelent = totalResourcesUsed * pointPerResource;

                        int pointsToUse = 0;
                        // At a rate other than 1 the line's unused part of a point carries over (ProductionLine.PointCredit).
                        double linePointsLeft = sector == 1 ? batchJob.ProductionPointsLeft
                            : Math.Max(0, Math.Ceiling(batchJob.ProductionPointsLeft / sector - prodLine.PointCredit - 1e-9));
                        industryPointsToUse = (float)Math.Min(industryPointsRemaining[designInfo.IndustryTypeID], linePointsLeft);
                        if (totalResourceStillReq == 0 || resourceSum <= 0)
                        {
                            // A design with 0 build points (a tiny design whose build cost cut to 0) is done once its
                            // inputs are in: spend nothing rather than pushing its points below 0 and never finishing.
                            pointsToUse = batchJob.ProductionPointsLeft <= 0 || linePointsLeft <= 0 ? 0 : Math.Max((int)industryPointsToUse, 1);
                        }
                        else
                        {
                            industryPointsToUse = Math.Min(industryPointsToUse, sector == 1 ? totalIPEquvelent : (float)(totalIPEquvelent / sector));
                            pointsToUse = (int)Math.Floor(industryPointsToUse);
                        }

                        // No inputs to work with at all: points only come from inputs, so nothing can be done however many
                        // points the line has. (This used to be guessed from "no progress and the cost is more than the
                        // line's points for the day", which left a job that fits in a day's points showing Queued.)
                        if (totalResourceStillReq > 0 && totalResourcesUsed == 0)
                        {
                            batchJob.Status = IndustryJobStatus.MissingResources;
                            break;
                        }

                        double energyPerJobPoint = energyFactor * sectorEnergy;
                        double energyPerPoint = batchJob.EnergyPerPoint * energyPerJobPoint * sector;
                        if (energyPerPoint > 0 && pointsToUse > 0)
                        {
                            double affordable = Math.Floor((energyBudget - energyUsed) / energyPerPoint + 1e-9);
                            if (affordable < pointsToUse)
                                pointsToUse = (int)Math.Max(0, affordable);
                            if (pointsToUse <= 0)
                                break; // the line's energy for today is spent
                        }

                        //construct only enough for the amount of resources we have.
                        long jobPoints = pointsToUse;
                        if (sector != 1)
                        {
                            double linePoints = pointsToUse + prodLine.PointCredit;
                            jobPoints = Math.Min(Math.Max(0, batchJob.ProductionPointsLeft), (long)Math.Floor(linePoints * sector + 1e-6));
                            prodLine.PointCredit = Math.Max(0, linePoints - jobPoints / sector);
                        }
                        batchJob.ProductionPointsLeft -= jobPoints;
                        // Energy and fuel follow the job points done, so the carried part of a point costs nothing twice.
                        energyUsed += jobPoints * batchJob.EnergyPerPoint * energyPerJobPoint;
                        batchJob.EnergyUsed += jobPoints * batchJob.EnergyPerPoint * energyPerJobPoint;
                        fuelUsed += jobPoints * batchJob.FuelPerPoint * energyPerJobPoint;
                        industryPointsRemaining[designInfo.IndustryTypeID] -= pointsToUse;

                        if(pointsToUse >= 1 || totalResourcesUsed > 0)
                        {
                            batchJob.Status = IndustryJobStatus.Processing;
                            worked = true;
                        }

                        if (batchJob.ProductionPointsLeft <= 0 && (totalResourceStillReq == 0 || resourceSum <= 0))
                        {
                            batchJob.Status = IndustryJobStatus.Completed;
                            designInfo.OnConstructionComplete(industryEntity, stockpile, prodLineID, batchJob, designInfo);
                            ProductionOutput.Record(industryDB, industryEntity.StarSysDateTime, designInfo);
                            if (industryEntity.TryGetDataBlob<Pulsar4X.Ships.SurfaceLinkDB>(out var link))
                                link.Products.Add(designInfo.UniqueID);

                            // The batch is done: a one-shot met its count, or a repeat job reset NumberCompleted to 0.
                            if (batchJob.NumberCompleted == batchJob.NumberOrdered
                                || (batchJob.Auto && batchJob.NumberCompleted == 0))
                            {
                                IndustrySeat.GrantForCompletedJob(industryEntity, industryEntity.StarSysDateTime);
                                RepeatEfficiency.BatchDone(prodLine, designInfo.UniqueID);
                                // The new count applies from the next batch on.
                                sector = Sectors.PointFactor(prodLine, designInfo) * RepeatEfficiency.Factor(prodLine, designInfo);
                            }
                        }
                    }
                }
                if (!worked)
                    RepeatEfficiency.Idle(prodLine);
                prodLine.EnergyUsedLastDay = energyUsed;
                prodLine.FuelUsedLastDay = fuelUsed;
            }

            // A finished or stalled job changes its line's draw, and a finished site-only facility
            // queues its assembly (which may carry scrap energy): refresh demand now, once.
            int queuedAfter = siteQueue != null ? siteQueue.BuildQueue.Count : 0;
            if (queuedAfter != queuedBefore || Pulsar4X.Energy.ColonyPowerProcessor.ProductionDrawKey(industryDB) != drawBefore)
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(industryEntity);
            else
                // Jobs took minerals out of the stores: a mine that was full may resume.
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshIfIdleStateChanged(industryEntity);
        }

        /// <summary>
        /// A refit job spends the yard's ship-refit points like any job spends its type's points.
        /// A job that cannot run (ship out of range, part missing) spends none and says why.
        /// When its points are paid the parts move, the job completes and leaves the line.
        /// </summary>
        static void AdvanceRefit(Entity yard, CargoStorageDB storage, IndustryAbilityDB.ProductionLine line, IndustryJob job, ref long pool)
        {
            var refit = job.Refit!;
            string? blocker = LocalConstructionProcessor.RefitBlocker(yard, storage, refit);
            job.WaitReason = blocker ?? "";
            if (blocker != null)
            {
                job.Status = IndustryJobStatus.MissingResources;
                // With an industry head seated, parts nobody has queued yet are queued (once).
                if (refit.MountDesignIds.Count > 0)
                    AutoQueueRefitParts(yard);
                return;
            }

            job.Status = IndustryJobStatus.Queued;
            long spend = Math.Min(pool, job.ProductionPointsLeft);
            if (spend > 0)
            {
                job.ProductionPointsLeft -= spend;
                pool -= spend;
                job.Status = IndustryJobStatus.Processing;
            }
            if (job.ProductionPointsLeft > 0)
                return;

            if (!LocalConstructionProcessor.TryApplyRefit(yard, storage, refit, out var heldReason))
            {
                job.WaitReason = heldReason ?? ShipRefitJob.WaitingFor + "parts";
                job.Status = IndustryJobStatus.MissingResources;
                return;
            }

            job.Status = IndustryJobStatus.Completed;
            job.NumberCompleted = 1;
            line.Jobs.Remove(job);
            LocalConstructionProcessor.PublishRefitCompleted(yard, refit);
        }

        /// <summary>
        /// One line's process capacity, kW: its facility's <see cref="Pulsar4X.Energy.PowerConsumerAtb"/>
        /// (<see cref="Pulsar4X.Energy.PowerConsumerAtb.EffectiveProcessCapacity_kW"/>, not the larger installed
        /// load it draws) x health. Null when the facility has no draw (it builds without an energy cap).
        /// </summary>
        internal static double? LineNameplate_kW(Entity industryEntity, string lineId)
        {
            if (!industryEntity.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                || !instances.AllComponents.TryGetValue(lineId, out var facility)
                || facility?.Design == null
                || !facility.Design.TryGetAttribute<Pulsar4X.Energy.PowerConsumerAtb>(out var consumer))
                return null;
            return consumer.EffectiveProcessCapacity_kW * Math.Clamp((double)facility.HealthPercent, 0, 1);
        }

        /// <summary>Energy a line may spend in one daily pass, kWh. Unlimited for a line with no nameplate.</summary>
        internal static double LineEnergyBudget_kWh(Entity industryEntity, string lineId, double powerShare)
        {
            var nameplate = LineNameplate_kW(industryEntity, lineId);
            if (nameplate == null)
                return double.PositiveInfinity;
            return nameplate.Value * 24 * Math.Clamp(powerShare, 0, 1);
        }

        internal static void ConsumeResources(CargoStorageDB fromCargo, ref IDictionary<string, long> toUse)
        {
            foreach (var kvp in toUse.ToArray())
            {
                if (!fromCargo.OwningEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                ICargoable? cargoItem = factionInfoDB.Data.CargoGoods.GetAny(kvp.Key);//fromCargo.OwningEntity.Manager.Game.StaticData.GetICargoable(kvp.Key);
                if (cargoItem is null)
                {
                    if (!fromCargo.OwningEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    if (getFactionOwnerFactionInfoDB.InternalComponentDesigns.TryGetValue(kvp.Key, out var design))
                    {
                        if (design != null)
                            cargoItem = (ICargoable)design;
                    }
                    else
                    {
                        throw new Exception("Cant build from non ICargoable Items");
                    }
                }
                // A component design counts both stacked under its design ID and as individual instances
                // (factory output is one entry per part); everything else is a plain stack.
                long amountUsedThisTick = Math.Min(fromCargo.GetUnitsStoredByDesign(cargoItem!, false), kvp.Value);

                if (amountUsedThisTick > 0)
                {
                    long used = fromCargo.RemoveUnitsByDesign(cargoItem!, amountUsedThisTick);
                    toUse[kvp.Key] -= used;
                }
            }
        }

        /// <summary>
        /// Resource units this job still needs for every remaining item (the current item's unpaid
        /// inputs plus a full recipe for each item not yet started). Used by <see cref="AutoAddSubJobs"/>
        /// so feeder jobs are sized for the whole parent order, not one unit.
        /// </summary>
        /// <summary>
        /// <see cref="RemainingResourceDemand(IndustryJob)"/> for one resource only, without building the dictionary
        /// (the market pass asks per policy row).
        /// </summary>
        internal static long RemainingResourceDemand(IndustryJob job, string cargoId)
        {
            if (job.ResourcesCosts == null || job.ResourcesCosts.Count == 0)
                return 0;
            if (!job.ResourcesCosts.TryGetValue(cargoId, out long cost))
                return 0;
            long leftover = Math.Max(0, job.NumberOrdered - job.NumberCompleted);
            if (leftover <= 0)
                return 0;
            long costSum = 0;
            foreach (var v in job.ResourcesCosts.Values)
                costSum += v;
            long remainingSum = 0;
            foreach (var v in job.ResourcesRequiredRemaining.Values)
                remainingSum += v;
            bool currentStarted = leftover > 0
                && (job.ProductionPointsLeft < job.ProductionPointsCost || remainingSum < costSum);
            long fullAfterCurrent = currentStarted ? leftover - 1 : leftover;
            long n = cost * fullAfterCurrent;
            if (currentStarted)
            {
                job.ResourcesRequiredRemaining.TryGetValue(cargoId, out long rem);
                n += rem;
            }
            return n > 0 ? n : 0;
        }

        internal static Dictionary<string, long> RemainingResourceDemand(IndustryJob job)
        {
            var demand = new Dictionary<string, long>();
            if (job.ResourcesCosts == null || job.ResourcesCosts.Count == 0)
                return demand;
            long leftover = Math.Max(0, job.NumberOrdered - job.NumberCompleted);
            if (leftover <= 0)
                return demand;
            long costSum = 0;
            foreach (var v in job.ResourcesCosts.Values)
                costSum += v;
            long remainingSum = 0;
            foreach (var v in job.ResourcesRequiredRemaining.Values)
                remainingSum += v;
            bool currentStarted = leftover > 0
                && (job.ProductionPointsLeft < job.ProductionPointsCost || remainingSum < costSum);
            long fullAfterCurrent = currentStarted ? leftover - 1 : leftover;
            foreach (var kv in job.ResourcesCosts)
            {
                long n = kv.Value * fullAfterCurrent;
                if (currentStarted)
                {
                    job.ResourcesRequiredRemaining.TryGetValue(kv.Key, out long rem);
                    n += rem;
                }
                if (n > 0)
                    demand[kv.Key] = n;
            }
            return demand;
        }

        /// <summary>
        /// A queued or in-progress job on this colony for <paramref name="itemGuid"/> that can still take more
        /// units (not a finished job). Prefers a job already
        /// being worked, then a queued one. Null when none exists.
        /// </summary>
        internal static IndustryJob? ExistingOpenJob(Entity colony, string itemGuid, IndustryJob? except = null)
        {
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return null;
            IndustryJob? queued = null;
            foreach (var line in industry.ProductionLines.Values)
            {
                foreach (var job in line.Jobs)
                {
                    if (ReferenceEquals(job, except) || job.Refit != null || job.Recycle != null || job.ItemGuid != itemGuid)
                        continue;
                    if (job.NumberCompleted >= job.NumberOrdered)
                        continue;
                    if (job.Status == IndustryJobStatus.Processing
                        || job.Status == IndustryJobStatus.MissingResources)
                        return job;
                    queued ??= job;
                }
            }
            return queued;
        }

        /// <summary>
        /// Adds <paramref name="extraBatches"/> to an existing open job for this design, then re-chains its
        /// feeders so they cover the new remaining demand. Returns false when there is no such job.
        /// </summary>
        internal static bool TryAddToExistingJob(Entity colony, IConstructableDesign design, ushort extraBatches,
            string why, out IndustryJob job, bool autoAddSubJobs = true, IndustryJob? except = null)
        {
            job = ExistingOpenJob(colony, design.UniqueID, except)!;
            if (job == null || extraBatches == 0)
                return false;
            int next = Math.Min(job.NumberOrdered + extraBatches, ushort.MaxValue);
            int added = next - job.NumberOrdered;
            if (added <= 0)
                return true;
            job.NumberOrdered = (ushort)next;
            ShipLogBook.NoteIndustryChange(colony,
                $"{HeadName(colony)} added {added} {job.Name} to the existing job ({why}); it is now {job.NumberOrdered}");
            if (autoAddSubJobs)
                AutoAddSubJobs(colony, job);
            return true;
        }

        /// <summary>
        /// Queues a one-shot job on this colony's fastest accepting line for each buildable input the stockpile is
        /// short of, recursively, and writes one colony log line per job, in the industry head's name. This is the
        /// industry head's work: the caller checks <see cref="ColonyAutomation.RunsIndustry"/> first.
        /// </summary>
        public static void AutoAddSubJobs(Entity industryEntity, IndustryJob job)
        {
            if(!industryEntity.TryGetDataBlob<CargoStorageDB>(out var stockpile))
            {
                throw new Exception("Tried to ConstructStuff on an entity with no CargoStorageDB");
            }
            if(!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB))
            {
                throw new Exception("Unable to find IndustryAbilityDB");
            }

            QueueFeeders(industryEntity, industryDB, InputShortfalls(industryEntity, RemainingResourceDemand(job), stockpile, job), job.Name);
        }

        /// <summary>
        /// The industry head's work for a site assembly just put on the colony's installation queue: jobs for the inputs it is
        /// short of, as <see cref="AutoAddSubJobs"/> does for a production job. What the queue's other assemblies still need counts
        /// too, so each is fed for its own. Does nothing with no one to do the head's work.
        /// </summary>
        internal static void FeedAssembly(Entity colony, LocalConstructionJob assembly)
        {
            if (assembly.ResourcesRemaining.Count == 0
                || !colony.TryGetDataBlob<CargoStorageDB>(out var stockpile)
                || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)
                || !colony.TryGetDataBlob<LocalConstructionDB>(out var construction)
                || !ColonyAutomation.RunsIndustry(colony))
                return;
            var required = assembly.ResourcesRemaining.Keys.ToDictionary(id => id,
                id => construction.BuildQueue.Sum(queued => queued.ResourcesRemaining.GetValueOrDefault(id)));
            QueueFeeders(colony, industryDB, InputShortfalls(colony, required, stockpile), assembly.Design.Name);
        }

        /// <summary>
        /// Drop pod parts 1224: the industry head's work for goods waiting to be packed at the colony: jobs for the drop pod parts it
        /// is short of <paramref name="parts"/>, less what queued jobs will make, so asking again adds nothing.
        /// </summary>
        internal static void FeedPacking(Entity colony, long parts)
        {
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var stockpile)
                || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)
                || !ColonyAutomation.RunsIndustry(colony))
                return;
            var required = new Dictionary<string, long> { [Pulsar4X.Api.DropPodPacking.PartsId] = parts };
            QueueFeeders(colony, industryDB, InputShortfalls(colony, required, stockpile), "packing cargo in drop pods");
        }

        static void QueueFeeders(Entity industryEntity, IndustryAbilityDB industryDB, List<InputShortfall> shortfalls, string forName)
        {
            foreach (var shortfall in shortfalls)
            {
                if (shortfall.Builder is not { } des)
                    continue; // a raw resource: nothing here can build it
                if (shortfall.QueueQuantity == 0)
                    continue; // jobs already queued on this colony cover the shortfall, so queuing twice adds nothing
                // An open one-shot job for this input takes the extra batches, so repeated chaining (a warehouse
                // minimum topped up a batch at a time, say) grows one feeder job instead of leaving many small ones.
                ushort toQueue = AddToOpenFeeder(industryEntity, des, shortfall.QueueQuantity, forName);
                if (toQueue == 0)
                    continue;
                IndustryJob newjob = new IndustryJob(des);
                newjob.InitialiseJob(toQueue, false);
                // A job no line here takes is not queued, so it gets no log line. Its inputs are still walked, as before.
                if (SetJobToFastest(industryDB, newjob))
                    ShipLogBook.NoteIndustryQueued(industryEntity, HeadName(industryEntity), toQueue, newjob.Name, forName);
                AutoAddSubJobs(industryEntity, newjob); //recursivly add jobs.
            }
        }

        /// <summary>
        /// Adds <paramref name="batches"/> to an open one-shot job on this colony that makes <paramref name="design"/>'s item,
        /// then re-chains that job's own feeders for the larger order. Repeat jobs and jobs a warehouse rule queued (clearing
        /// the rule could cancel them) are left alone. Returns the batches that did not fit, for a new job: all of them when
        /// there is no such job, the overflow when the job is at what a job can hold (65535).
        /// </summary>
        static ushort AddToOpenFeeder(Entity colony, IConstructableDesign design, ushort batches, string forName)
        {
            if (batches == 0 || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return batches;
            IndustryJob? target = null;
            IndustryJob? queued = null;
            foreach (var line in industry.ProductionLines.Values)
            {
                foreach (var job in line.Jobs)
                {
                    if (job.Auto || job.Refit != null || job.Recycle != null || job.StockRuleCargoId != null
                        || job.ItemGuid != design.UniqueID || job.NumberCompleted >= job.NumberOrdered)
                        continue;
                    if (job.Status == IndustryJobStatus.Processing || job.Status == IndustryJobStatus.MissingResources)
                    {
                        target = job;
                        break;
                    }
                    queued ??= job;
                }
                if (target != null)
                    break;
            }
            target ??= queued;
            if (target == null)
                return batches;
            int next = Math.Min(target.NumberOrdered + batches, ushort.MaxValue);
            int added = next - target.NumberOrdered;
            if (added <= 0)
                return batches;
            target.NumberOrdered = (ushort)next;
            ShipLogBook.NoteIndustryChange(colony,
                $"{HeadName(colony)} added {added} {target.Name} to the existing job (inputs for {forName}); it is now {target.NumberOrdered}");
            AutoAddSubJobs(colony, target);
            return (ushort)(batches - added);
        }

        /// <summary>
        /// One input a job needs more of than the colony's stockpile holds. The same numbers drive
        /// <see cref="AutoAddSubJobs"/> and the missing-inputs API view, so a one-click "queue this input" matches chaining.
        /// </summary>
        internal readonly record struct InputShortfall(string ResourceId, ICargoable Item, long Required, long InStock, long Queued = 0)
        {
            /// <summary>Units still needed: required minus stock. Always above 0 for a returned shortfall.</summary>
            public long Short => Required - InStock;

            /// <summary>Units still to make: the shortfall less what queued jobs will make (<see cref="Queued"/>, in units). 0 when they cover it.</summary>
            public long ToQueue => Math.Max(0, Short - Queued);

            /// <summary>Units one job item (one batch) makes: the recipe's <c>OutputAmount</c>, or 1 when it is 0 or the input cannot be built.</summary>
            public long OutputPerJob => OutputPerItem(Builder);

            /// <summary>The design that builds this input, or null for a raw resource that cannot be built.</summary>
            public IConstructableDesign? Builder => Item as IConstructableDesign;

            /// <summary>
            /// The quantity (batches, <c>NumberOrdered</c>) of a one-shot feeder job for what is still to make:
            /// <c>ceil(ToQueue / OutputPerJob)</c>, capped at what a job can hold (65535). 40 units short of a recipe
            /// that makes 2 per batch queues 20; 41 queues 21.
            /// </summary>
            public ushort QueueQuantity => (ushort)Math.Min((ToQueue + OutputPerJob - 1) / OutputPerJob, ushort.MaxValue);
        }

        /// <summary>
        /// Every input in <paramref name="required"/> (the current item's remaining resource needs, by id) that the
        /// stockpile holds less of. Inputs the faction has no cargo good or design for are skipped. Each carries how much
        /// the colony's queued jobs will still make of it (<see cref="QueuedOutput"/>), so feeding the same input twice
        /// only queues what is still short. What the colony's other queued jobs still need of the input
        /// (<see cref="RemainingResourceDemand"/>) is taken from the stock first, then from that queued output, so four jobs
        /// needing 10,000 each are fed 40,000 in all. <paramref name="parent"/> is the job asking: it never counts as its
        /// own supply or demand.
        /// </summary>
        /// <summary>Units one batch of the design makes: its <c>OutputAmount</c>, with 0 (or no design) counted as 1.</summary>
        internal static long OutputPerItem(IConstructableDesign? design)
            => design == null ? 1 : Math.Max(1, (long)design.OutputAmount);

        internal static List<InputShortfall> InputShortfalls(Entity colony, IReadOnlyDictionary<string, long> required, CargoStorageDB? stockpile, IndustryJob? parent = null)
        {
            var found = new List<InputShortfall>();
            if (!colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            // What the colony's other queued jobs still need of these inputs. It claims the stock first, then what the
            // queued jobs will make, so one feeder's output is not counted as supply for every job that needs it.
            var otherDemand = new Dictionary<string, long>();
            if (colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            {
                foreach (var line in industry.ProductionLines.Values)
                {
                    foreach (var other in line.Jobs)
                    {
                        if (ReferenceEquals(other, parent) || other.Refit != null || other.Recycle != null)
                            continue;
                        foreach (var (id, units) in RemainingResourceDemand(other))
                        {
                            if (required.ContainsKey(id))
                                otherDemand[id] = otherDemand.GetValueOrDefault(id) + units;
                        }
                    }
                }
            }
            foreach (var kvp in required)
            {
                ICargoable? cargoItem = info.Data.CargoGoods.GetAny(kvp.Key);
                if (cargoItem is null)
                {
                    if (info.IndustryDesigns.TryGetValue(kvp.Key, out var design) && design != null)
                        cargoItem = (ICargoable)design;
                    else
                        continue;
                }
                long others = otherDemand.GetValueOrDefault(kvp.Key);
                long stored = stockpile?.GetUnitsStoredByDesign(cargoItem, false) ?? 0;
                long inStock = Math.Max(0, stored - others);
                if (kvp.Value - inStock > 0)
                {
                    long queued = cargoItem is IConstructableDesign builder ? QueuedOutput(colony, builder, parent) : 0;
                    long othersAfterStock = Math.Max(0, others - stored);
                    found.Add(new InputShortfall(kvp.Key, cargoItem, kvp.Value, inStock, Math.Max(0, queued - othersAfterStock)));
                }
            }
            return found;
        }

        /// <summary>
        /// Units of <paramref name="design"/>'s item the jobs already queued on the colony's lines will still make, in
        /// the same item units as the shortfall: per job, the batches left in its current batch (ordered less completed)
        /// times the recipe's <c>OutputAmount</c> (0 counts as 1). A repeat job counts only its current batch. <paramref name="except"/> (the parent job) and refit jobs are skipped.
        /// </summary>
        internal static long QueuedOutput(Entity colony, IConstructableDesign design, IndustryJob? except = null)
        {
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return 0;
            long units = 0;
            long perBatch = OutputPerItem(design);
            foreach (var line in industry.ProductionLines.Values)
            {
                foreach (var queued in line.Jobs)
                {
                    if (ReferenceEquals(queued, except) || queued.Refit != null || queued.ItemGuid != design.UniqueID)
                        continue;
                    units += Math.Max(0, queued.NumberOrdered - queued.NumberCompleted) * perBatch;
                }
            }
            return units;
        }

        /// <summary>
        /// <see cref="QueuedOutput"/> for every faction design the colony's lines have a job for. Designs with none are left out.
        /// </summary>
        internal static Dictionary<string, long> QueuedSupply(Entity colony, FactionInfoDB info)
        {
            var supply = new Dictionary<string, long>();
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return supply;
            foreach (var line in industry.ProductionLines.Values)
            {
                foreach (var job in line.Jobs)
                {
                    if (job.Refit != null || job.Recycle != null || supply.ContainsKey(job.ItemGuid)
                        || !info.IndustryDesigns.TryGetValue(job.ItemGuid, out var design) || design == null)
                        continue;
                    long units = QueuedOutput(colony, design);
                    if (units > 0)
                        supply[job.ItemGuid] = units;
                }
            }
            return supply;
        }

        /// <summary>
        /// The industry head's work for refits: every part the colony's waiting refit jobs still want (no stored part to
        /// claim) is queued on the fastest line that builds it, less what jobs already queued on the colony will make,
        /// so it never queues twice. Feeders are chained like <see cref="AutoAddSubJobs"/>. Does nothing without a
        /// seated head. Returns the number of jobs queued.
        /// </summary>
        internal static int AutoQueueRefitParts(Entity colony)
        {
            if (!ColonyAutomation.RunsIndustry(colony)
                || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)
                || colony.GetFactionOwner == null
                || !colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info))
                return 0;

            // Wanted parts by design, over every refit on the colony's lines, with the first refit that wants each.
            // Parts already in stock are claimed first, so only what is truly missing is queued.
            colony.TryGetDataBlob<CargoStorageDB>(out var storage);
            var wanted = new Dictionary<string, (long Count, string ForJob)>();
            foreach (var (_, job) in ShipRefitJob.JobsOf(colony).ToList())
            {
                if (storage != null && job.Refit!.MountDesignIds.Count > 0)
                    LocalConstructionProcessor.ClaimStoredParts(colony, storage, job.Refit);
                foreach (var id in job.Refit!.MountDesignIds)
                {
                    wanted.TryGetValue(id, out var entry);
                    wanted[id] = (entry.Count + 1, entry.ForJob ?? job.Name);
                }
            }

            int queuedJobs = 0;
            foreach (var (id, (count, forJob)) in wanted)
            {
                if (!info.IndustryDesigns.TryGetValue(id, out var design) || design == null)
                    continue;
                long toMake = count - QueuedOutput(colony, design);
                if (toMake <= 0)
                    continue; // jobs already queued here cover it
                long perBatch = OutputPerItem(design);
                var newJob = new IndustryJob(design);
                newJob.InitialiseJob((ushort)Math.Min((toMake + perBatch - 1) / perBatch, ushort.MaxValue), false);
                if (!SetJobToFastest(industryDB, newJob))
                    continue; // no line here builds it
                queuedJobs++;
                ShipLogBook.NoteIndustryQueued(colony, HeadName(colony), newJob.NumberOrdered, newJob.Name, forJob);
                AutoAddSubJobs(colony, newJob);
            }
            return queuedJobs;
        }

        internal static string HeadName(Entity colony)
        {
            if (GameEngine.People.IndustrySeat.TryGetHead(colony, out var head)
                && head.TryGetDataBlob<Pulsar4X.People.CommanderDB>(out var db)
                && !string.IsNullOrEmpty(db.Name))
                return db.Name;
            if (ColonyAutomation.Administrator(colony) is { Name.Length: > 0 } administrator)
                return administrator.Name;
            return "head";
        }

        /// <summary>
        /// The colony line that builds this industry type fastest, or null when none takes it. Shipyards take only ships, and
        /// <paramref name="zeroG"/> (<see cref="Sectors.ZeroGOf"/>) says which of the ground and zero-G lines do.
        /// </summary>
        internal static string? FastestLineId(IndustryAbilityDB industrydb, string typID, string? zeroG = null)
        {
            if (string.IsNullOrEmpty(typID))
                return null;
            (string lineID, double rate) bestLine = (String.Empty, 0);
            foreach (var line in industrydb.ProductionLines)
            {
                double rate = line.Value.IndustryTypeRates.GetValueOrDefault(typID, -1);
                // A shipyard may still list component-construction from an older design.
                // Missing parts belong on a factory, not in a slip.
                if (IsShipyardLine(line.Value) && typID != ShipAssemblyIndustryType)
                    rate = -1;
                if (!Sectors.TakesZeroG(line.Value, zeroG))
                    rate = -1;
                else if (zeroG == Sectors.ZeroGBonus && Sectors.IsZeroGLine(line.Value))
                    rate *= Sectors.ZeroGPoints;
                if (rate > bestLine.rate)
                    bestLine = (line.Key, rate);
            }
            return bestLine.lineID == String.Empty ? null : bestLine.lineID;
        }

        internal static bool SetJobToFastest(IndustryAbilityDB industrydb, IndustryJob job)
        {
            if (TrySplitJob(industrydb, job))
                return true;
            var lineId = ColonyAutomation.LineFor(industrydb, job);
            if (lineId == null)
                return false;
            AddJob(industrydb, lineId, job);
            return true;
        }

        /// <summary>
        /// Remaining industry points on a job: the current item's leftover points plus a full cost for
        /// each item that has not been started. Zero when the order is already complete.
        /// </summary>
        internal static long RemainingIndustryPoints(IndustryJob job)
        {
            int unfinished = job.NumberOrdered - job.NumberCompleted;
            if (unfinished <= 0)
                return 0;
            long current = Math.Max(0, job.ProductionPointsLeft);
            return current + job.ProductionPointsCost * (unfinished - 1);
        }

        /// <summary>
        /// A job is large when its remaining industry points strictly exceed the fastest eligible
        /// line's daily rate for that type — more than one day of work on the best line. Factory split
        /// also needs a seated industry head who knows the technique and at least two eligible lines.
        /// </summary>
        internal static bool IsLargeJob(IndustryJob job, IReadOnlyList<(string LineId, int Rate)> eligible)
        {
            if (eligible == null || eligible.Count == 0)
                return false;
            int fastest = 0;
            foreach (var line in eligible)
                if (line.Rate > fastest)
                    fastest = line.Rate;
            return fastest > 0 && RemainingIndustryPoints(job) > fastest;
        }

        /// <summary>Eligible factory lines for this industry type and zero-G tag. Shipyards take only ships.</summary>
        internal static List<(string LineId, int Rate)> EligibleLines(IndustryAbilityDB industrydb, string typID, string? zeroG = null)
        {
            var lines = new List<(string LineId, int Rate)>();
            foreach (var line in industrydb.ProductionLines)
            {
                if (!line.Value.IndustryTypeRates.TryGetValue(typID, out int rate) || rate <= 0)
                    continue;
                if (IsShipyardLine(line.Value) && typID != ShipAssemblyIndustryType)
                    continue;
                if (!Sectors.TakesZeroG(line.Value, zeroG))
                    continue;
                lines.Add((line.Key, rate));
            }
            lines.Sort((a, b) => string.CompareOrdinal(a.LineId, b.LineId));
            return lines;
        }

        /// <summary>Remaining industry points already queued on this line.</summary>
        internal static long LineQueueLoad(IndustryAbilityDB.ProductionLine line)
        {
            long load = 0;
            foreach (var job in line.Jobs)
                load += RemainingIndustryPoints(job);
            return load;
        }

        /// <summary>
        /// When the seated industry head knows Factory split and the job is large, place N jobs across
        /// eligible lines so amounts sum to the original order. Shares aim at a common finish time given
        /// each line's rate and current queue load. The original job object is not queued (callers may
        /// still use it as the AutoAddSubJobs demand template). Returns false when today's single-line
        /// placement should be used instead.
        /// </summary>
        internal static bool TrySplitJob(IndustryAbilityDB industrydb, IndustryJob job)
        {
            if (job.Refit != null || job.Recycle != null)
                return false;
            var colony = industrydb.OwningEntity;
            if (colony == null || !colony.IsValid)
                return false;
            if (!CommanderTechniques.KnowsFactorySplit(colony))
                return false;
            var eligible = EligibleLines(industrydb, job.TypeID, job.ZeroG);
            if (eligible.Count < 2 || !IsLargeJob(job, eligible))
                return false;
            int leftover = job.NumberOrdered - job.NumberCompleted;
            if (leftover <= 1)
                return false;
            var shares = AllocateBatches(industrydb, eligible, leftover, job.ProductionPointsCost);
            int placed = 0;
            foreach (var (lineId, batches) in shares)
            {
                if (batches <= 0)
                    continue;
                AddJob(industrydb, lineId, job.CopyForSplit((ushort)batches));
                placed += batches;
            }
            return placed > 0;
        }

        /// <summary>
        /// Integer batches per line that sum to <paramref name="batches"/>. Weights come from an
        /// equal-finish-time allocation: work_i = max(0, rate_i * T - queue_i), with T chosen so the
        /// points sum to the new job. Remainders go to the largest fractional share (line id breaks ties).
        /// </summary>
        internal static List<(string LineId, int Batches)> AllocateBatches(
            IndustryAbilityDB industrydb, IReadOnlyList<(string LineId, int Rate)> eligible,
            int batches, long costPerItem)
        {
            var result = new List<(string LineId, int Batches)>();
            if (batches <= 0 || eligible.Count == 0)
                return result;

            var active = new List<(string LineId, int Rate, long Queue)>();
            foreach (var (lineId, rate) in eligible)
            {
                if (rate <= 0)
                    continue;
                long queue = LineQueueLoad(industrydb.ProductionLines[lineId]);
                active.Add((lineId, rate, queue));
            }
            if (active.Count == 0)
                return result;

            long work = costPerItem > 0 ? costPerItem * batches : batches;
            while (active.Count > 1)
            {
                long sumRate = 0, sumQueue = 0;
                foreach (var line in active)
                {
                    sumRate += line.Rate;
                    sumQueue += line.Queue;
                }
                if (sumRate <= 0)
                    break;
                double t = (work + sumQueue) / (double)sumRate;
                var next = new List<(string LineId, int Rate, long Queue)>();
                foreach (var line in active)
                {
                    if (line.Queue < t * line.Rate)
                        next.Add(line);
                }
                if (next.Count == active.Count || next.Count == 0)
                    break;
                active = next;
            }

            long sumRateFinal = 0, sumQueueFinal = 0;
            foreach (var line in active)
            {
                sumRateFinal += line.Rate;
                sumQueueFinal += line.Queue;
            }
            var ideals = new List<(string LineId, double Points)>();
            if (sumRateFinal > 0)
            {
                double t = (work + sumQueueFinal) / (double)sumRateFinal;
                foreach (var line in active)
                    ideals.Add((line.LineId, Math.Max(0, t * line.Rate - line.Queue)));
            }
            else
            {
                foreach (var line in active)
                    ideals.Add((line.LineId, 0));
            }

            // Floor in batch units, then largest-remainder to preserve the sum.
            var floors = new List<(string LineId, int Batches, double Fraction)>();
            int assigned = 0;
            foreach (var (lineId, points) in ideals)
            {
                double exact = costPerItem > 0 ? points / costPerItem : points;
                int floor = (int)Math.Floor(exact + 1e-12);
                if (floor < 0)
                    floor = 0;
                floors.Add((lineId, floor, exact - floor));
                assigned += floor;
            }
            int remain = batches - assigned;
            floors.Sort((a, b) =>
            {
                int cmp = b.Fraction.CompareTo(a.Fraction);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.LineId, b.LineId);
            });
            // If flooring overshot (shouldn't with positive remainders), take from the smallest fraction.
            if (remain < 0)
            {
                for (int i = floors.Count - 1; i >= 0 && remain < 0; i--)
                {
                    int take = Math.Min(floors[i].Batches, -remain);
                    floors[i] = (floors[i].LineId, floors[i].Batches - take, floors[i].Fraction);
                    remain += take;
                }
            }
            else
            {
                int i = 0;
                while (remain > 0 && floors.Count > 0)
                {
                    var row = floors[i];
                    floors[i] = (row.LineId, row.Batches + 1, row.Fraction);
                    remain--;
                    i = (i + 1) % floors.Count;
                }
            }

            // Put leftover (if every floor was 0 and remain went one-by-one) already handled.
            // Lines that received 0 batches are omitted; they stay unused.
            floors.Sort((a, b) => string.CompareOrdinal(a.LineId, b.LineId));
            foreach (var row in floors)
            {
                if (row.Batches > 0)
                    result.Add((row.LineId, row.Batches));
            }

            // Safety: if rounding dropped everything, fall back so the caller places on the fastest line.
            int sum = 0;
            foreach (var row in result)
                sum += row.Batches;
            if (sum != batches)
                result.Clear();
            return result;
        }
    }
}
