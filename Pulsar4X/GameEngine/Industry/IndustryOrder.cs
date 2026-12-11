using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Engine.Orders;

namespace Pulsar4X.Industry
{
    public class IndustryOrder2 : EntityAction
    {

        public override string Name
        {
            get
            {
                return "Industry: " + OrderType.ToString();
            }
        }


        public override string Details => "Instant";

        public enum OrderTypeEnum
        {
            NewJob,
            CancelJob,
            ChangePriority,
            EditJob
        }
        public OrderTypeEnum OrderType;

        public string ItemID { get; set; }
        public ushort NumberOrderd { get; set; }
        public bool RepeatJob { get; set; } = false;
        public bool AutoInstall { get; set; } = false;

        /// <summary>Edit orders: the stock level to set ("when stock drops below"), or null for a plain repeat job.</summary>
        public long? StockThreshold { get; set; }

        /// <summary>
        /// Plan orders (RunIndustryPlan, RunMarketPlan) set this false. Even when true, feeder jobs are queued only
        /// while the colony has an industry head seated (<see cref="GameEngine.People.IndustrySeat"/>); the head
        /// always chains, so there is no per-job choice for a player to make.
        /// </summary>
        public bool AutoAddSubJobs { get; set; } = true;
        public short Delta { get; set; }

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InteractWithSelf;
        public override bool IsBlocking => true; //?why block?



        private string productionLineID;
        internal override Entity EntityCommanding{get{return _entityCommanding;}}


        private Entity _factionEntity;
        // private ComponentDesign _design;
        private IndustryJob _job;



        public static IndustryOrder2 CreateNewJobOrder(
            int factionGuid, Entity thisEntity, string productionLineID,
            IndustryJob jobItem
        )
        {

            IndustryOrder2 order = new IndustryOrder2(factionGuid, thisEntity);
            order._job = jobItem;
            order.OrderType = OrderTypeEnum.NewJob;
            order.ItemID = jobItem.ItemGuid;
            order.productionLineID = productionLineID;
            return order;
        }



        public static IndustryOrder2 CreateCancelJobOrder(
            int factionGuid, Entity thisEntity, string productionLineID,
            string OrderID
        )
        {
            IndustryOrder2 order = new IndustryOrder2(factionGuid, thisEntity);
            order.OrderType = OrderTypeEnum.CancelJob;
            order.ItemID = OrderID;
            order.productionLineID = productionLineID;
            return order;
        }

        public static IndustryOrder2 CreateChangePriorityOrder(
            int factionGuid, Entity thisEntity,
            string productionLineID,
            string OrderID, short delta
        )
        {
            IndustryOrder2 order = new IndustryOrder2(factionGuid, thisEntity);
            order.OrderType = OrderTypeEnum.ChangePriority;
            order.ItemID = OrderID;
            order.Delta = delta;
            order.productionLineID = productionLineID;
            return order;
        }

        public static IndustryOrder2 CreateEditJobOrder(
            int factionGuid, Entity thisEntity, string productionLineID,
            string OrderID, ushort quantity = 1, bool repeatJob = false, bool autoInstall = false, long? stockThreshold = null
        )
        {
            IndustryOrder2 order = new IndustryOrder2(factionGuid, thisEntity);
            order.OrderType = OrderTypeEnum.EditJob;
            order.ItemID = OrderID;
            order.NumberOrderd = quantity;
            order.RepeatJob = repeatJob;
            order.AutoInstall = autoInstall;
            order.StockThreshold = stockThreshold;
            order.productionLineID = productionLineID;
            return order;
        }


        private IndustryOrder2(int factionGuid, Entity thisEntity)
        {
            RequestingFactionGuid = factionGuid;
            EntityCommandingGuid = thisEntity.Id;
            CreatedDate = thisEntity.StarSysDateTime;
            UseActionLanes = false;
        }


        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning)
            {
                if (OrderType == OrderTypeEnum.NewJob && _job == null)
                {
                    Fail("The industry job is missing.");
                    return;
                }
                switch (OrderType)
                {
                    case OrderTypeEnum.NewJob:
                    {
                        if (_entityCommanding.TryGetDataBlob<IndustryAbilityDB>(out var industry)
                            && industry.ProductionLines.TryGetValue(productionLineID, out var line)
                            && _factionEntity.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                            && factionInfo.IndustryDesigns.TryGetValue(_job.ItemGuid, out var jobDesign)
                            && !IndustryTools.LineAccepts(line, jobDesign))
                        {
                            Fail(IndustryTools.RejectionReason(line, jobDesign));
                            return;
                        }
                        // Engine-side callers (plans, NPCs) come here without the command translator.
                        if (_factionEntity.TryGetDataBlob<FactionInfoDB>(out var obsoleteInfo)
                            && obsoleteInfo.IndustryDesigns.TryGetValue(_job.ItemGuid, out var newDesign)
                            && ObsoleteDesigns.IsObsolete(newDesign))
                        {
                            Fail(ObsoleteDesigns.Refusal);
                            return;
                        }
                        // A stock order idles until the stock drops, and chains its feeders when a batch starts instead.
                        if (_job.StockThreshold is long level)
                        {
                            var stockDesign = IndustryTools.StockDesign(_entityCommanding, _job);
                            string? refusal = stockDesign == null
                                ? "The design is missing."
                                : IndustryTools.StockOrderRefusal(_entityCommanding, stockDesign, _job.Auto, level);
                            if (refusal != null)
                            {
                                Fail(refusal);
                                return;
                            }
                            IndustryTools.StockOrderIdles(_entityCommanding, _job, stockDesign!);
                        }
                        else if (AutoAddSubJobs && GameEngine.People.IndustrySeat.HasHead(_entityCommanding))
                            IndustryTools.AutoAddSubJobs(_entityCommanding, _job);
                        IndustryTools.AddJob(_entityCommanding, productionLineID, _job);
                        string lineName = productionLineID;
                        if (_entityCommanding.GetDataBlob<IndustryAbilityDB>().ProductionLines.TryGetValue(productionLineID, out var queuedLine)
                            && !string.IsNullOrEmpty(queuedLine.Name))
                            lineName = queuedLine.Name;
                        ShipLogBook.NoteIndustryJob(_entityCommanding, _job.NumberOrdered, _job.Name, lineName, _job.Auto, _job.StockThreshold);
                    }
                        break;
                    case OrderTypeEnum.CancelJob:
                    {
                        var found = FindQueuedJob();
                        IndustryTools.CancelExsistingJob(_entityCommanding, productionLineID, ItemID);
                        if (found.job != null)
                            ShipLogBook.NoteIndustryChange(_entityCommanding, $"cancelled {found.job.Name} on {found.lineName}");
                        break;
                    }
                    case OrderTypeEnum.EditJob:
                    {
                        var found = FindQueuedJob();
                        if (StockThreshold is long level && found.job != null)
                        {
                            var stockDesign = IndustryTools.StockDesign(_entityCommanding, found.job);
                            string? refusal = stockDesign == null
                                ? "The design is missing."
                                : IndustryTools.StockOrderRefusal(_entityCommanding, stockDesign, RepeatJob, level);
                            if (refusal != null)
                            {
                                Fail(refusal);
                                return;
                            }
                        }
                        IndustryTools.EditExsistingJob(_entityCommanding, productionLineID, ItemID, RepeatJob, NumberOrderd, AutoInstall, StockThreshold);
                        if (found.job != null)
                            ShipLogBook.NoteIndustryChange(_entityCommanding,
                                $"changed {found.job.Name} on {found.lineName} to {NumberOrderd}{ShipLogBook.IndustryRepeatNote(RepeatJob, StockThreshold)}");
                        break;
                    }
                    case OrderTypeEnum.ChangePriority:
                    {
                        var found = FindQueuedJob();
                        int before = found.job == null ? -1 : found.jobs!.IndexOf(found.job);
                        IndustryTools.ChangeJobPriority(_entityCommanding, productionLineID, ItemID, Delta);
                        int after = found.job == null ? -1 : found.jobs!.IndexOf(found.job);
                        // A job already at the end it was pushed to does not move, so it writes nothing.
                        if (found.job != null && after != before)
                            ShipLogBook.NoteIndustryChange(_entityCommanding,
                                $"moved {found.job.Name} {(after < before ? "up" : "down")} on {found.lineName}");
                        break;
                    }
                }


                IsRunning = true;
            }
        }

        // The job this order names (by job id) on its line, with the line's display name, for the colony log.
        private (IndustryJob? job, List<IndustryJob>? jobs, string lineName) FindQueuedJob()
        {
            if (_entityCommanding.TryGetDataBlob<IndustryAbilityDB>(out var industry)
                && industry.ProductionLines.TryGetValue(productionLineID, out var line))
            {
                var job = line.Jobs.Find(j => j.JobID == ItemID);
                if (job != null)
                    return (job, line.Jobs, string.IsNullOrEmpty(line.Name) ? productionLineID : line.Name);
            }
            return (null, null, productionLineID);
        }

        internal override bool IsValidCommand(Game game)
        {

            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            {
                var factionInfo = _factionEntity.GetDataBlob<FactionInfoDB>();
                //_job.InitialiseJob(factionInfo, _entityCommanding, ItemID, NumberOrderd, RepeatJob);

                /* TODO: should we check this? do we need to?
                if (factionInfo.ComponentDesigns.ContainsKey(ItemID))
                {
                    _design = factionInfo.ComponentDesigns[ItemID];
                    _job = new ConstructJob(_design, NumberOrderd, RepeatJob);
                    if (_design.IndustryTypeID.HasFlag(IndustryTypeID.Installations))
                        _job.InstallOn = _entityCommanding;
                    return true;

                }
                */
                return true;
            }
            return false;
        }

        internal override bool IsFinished()
        {
            if (_job == null)
                return _isFinished;
            if (_job.Auto == false && _job.NumberCompleted == _job.NumberOrdered)
            {
                _isFinished = true;
            }
            else
            {
                _isFinished = false;
            }
            return _isFinished;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }

    }
}