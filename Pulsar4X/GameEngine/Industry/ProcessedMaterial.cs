using System;
using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Api;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry
{
    public class ProcessedMaterial : ProcessedMaterialBlueprint, ICargoable, IConstructableDesign
    {
        public int ID { get; private set; } = Game.GetEntityID();
        public bool IsValid { get; set; } = true;

        public ProcessedMaterial() { }

        public ProcessedMaterial(ProcessedMaterialBlueprint blueprint)
        {
            FullIdentifier = blueprint.FullIdentifier;
            UniqueID = blueprint.UniqueID;
            Name = blueprint.Name;
            Formulas = blueprint.Formulas;
            ResourceCosts = blueprint.ResourceCosts;
            IndustryPointCosts = blueprint.IndustryPointCosts;
            IndustryTypeID = blueprint.IndustryTypeID;
            Description = blueprint.Description;
            GuiHints = blueprint.GuiHints;
            WealthCost = blueprint.WealthCost;
            OutputAmount = blueprint.OutputAmount;
            CargoTypeID = blueprint.CargoTypeID;
            MassPerUnit = blueprint.MassPerUnit;
            VolumePerUnit = blueprint.VolumePerUnit;
            EnergyCost = blueprint.EnergyCost;
            FuelEnergyCost = blueprint.FuelEnergyCost;
            SiftReturnFraction = blueprint.SiftReturnFraction;
            Blend = blueprint.Blend;
            ScrapRecoveryYield = blueprint.ScrapRecoveryYield;
            ScrapLeavesResidue = blueprint.ScrapLeavesResidue;
            ByProducts = blueprint.ByProducts;
            ScrapShare = blueprint.ScrapShare;
            Sector = blueprint.Sector;
            ZeroG = blueprint.ZeroG;
            CivilianTier = blueprint.CivilianTier;
        }

        /// <summary>Default batch energy, kWh, when the recipe sets no EnergyCost (IP x EnergyPerPoint).</summary>
        [Newtonsoft.Json.JsonIgnore]
        internal double FallbackEnergyCost { get; set; }

        /// <summary>Refining energy of one batch, kWh: the recipe's EnergyCost, else the fallback.</summary>
        double IConstructableDesign.EnergyCost => BatchEnergy;

        /// <summary>Refining energy of one batch, kWh: the recipe's EnergyCost, else the fallback.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public double BatchEnergy => EnergyCost is double e && double.IsFinite(e) ? Math.Max(0, e) : FallbackEnergyCost;

        public void OnConstructionComplete(Entity industryEntity, CargoStorageDB storage, string productionLine, IndustryJob batchJob, IConstructableDesign designInfo)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            ProcessedMaterial material = (ProcessedMaterial)designInfo;
            if (Sifting.IsSifting(material))
                Sifting.AddReturns(industryEntity, storage, material);
            else if (ScrapRecycling.IsRecycling(material))
                ScrapRecycling.AddReturns(industryEntity, storage, material, batchJob);
            else if (material.UniqueID == BlendMath.LuxuryId)
                Blends.Add(storage, material, (long)OutputAmount, new Dictionary<string, double> { [Blends.LuxuryOrigin(industryEntity)] = 1 });
            else if (OutputAmount > 0 && Pulsar4X.Colonies.CivilianTiers.IsFood(material) && batchJob.InputBlend is { Count: > 0 } eaten)
            {
                Blends.Add(storage, material, (long)OutputAmount, eaten);
                batchJob.InputBlend = null;
                batchJob.InputBlendKg = 0;
            }
            else if (OutputAmount > 0)
                storage.AddCargoByUnit(material, (long)OutputAmount);
            Sectors.AddByProducts(industryEntity, storage, material, Sectors.HasZeroGBonus(industryDB.ProductionLines[productionLine], material));

            batchJob.ResourcesRequiredRemaining = new Dictionary<string, long>(material.ResourceCosts);
            batchJob.ProductionPointsLeft = batchJob.ProductionPointsCost; //and reset the points left for the next job in the batch.
            batchJob.NumberCompleted += 1;

            if (batchJob.NumberCompleted == batchJob.NumberOrdered)
            {
                industryDB.ProductionLines[productionLine].Jobs.Remove(batchJob);
                if (batchJob.Auto)
                {
                    batchJob.NumberCompleted = 0;
                    industryDB.ProductionLines[productionLine].Jobs.Add(batchJob);
                }
            }
        }
    }
}