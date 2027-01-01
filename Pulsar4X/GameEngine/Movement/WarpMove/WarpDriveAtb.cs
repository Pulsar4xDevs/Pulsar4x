using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.Components;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{
    public class WarpDriveAtb : IComponentDesignAttribute
    {


        [JsonProperty]
        public double WarpPower { get; internal set; }

        public string EnergyType { get; internal set; }
        public double BubbleCreationCost { get; internal set; }
        public double BubbleSustainCost { get; internal set; }
        public double BubbleCollapseCost { get; internal set; }
        public double Coupling { get; internal set; }
        public double BleedFraction { get; internal set; }

        public WarpDriveAtb()
        {
        }

        public WarpDriveAtb(double power)
        {
            WarpPower = power;
        }

        public WarpDriveAtb(int warpPower)
        {
            WarpPower = warpPower;
        }

        public WarpDriveAtb(WarpDriveAtb ability)
        {
            WarpPower = ability.WarpPower;
        }

        public WarpDriveAtb(double warpPower, string energyType, double creationCost, double sustainCost, double bubbleCollapseCost)
        {
            WarpPower = warpPower;
            EnergyType = energyType;
            BubbleCreationCost = creationCost;
            BubbleSustainCost = sustainCost;
            BubbleCollapseCost = bubbleCollapseCost;
        }

        public WarpDriveAtb(double warpPower, string energyType, double creationCost, double sustainCost, double bubbleCollapseCost, double coupling, double bleed)
            : this(warpPower, energyType, creationCost, sustainCost, bubbleCollapseCost)
        {
            Coupling = coupling;
            BleedFraction = bleed;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (componentInstance == null)
            {
                // Direct unit-test call with no ComponentInstance in ComponentInstancesDB.
                if (!parentEntity.TryGetDataBlob<WarpAbilityDB>(out var synthetic))
                {
                    synthetic = new WarpAbilityDB
                    {
                        EnergyType = EnergyType,
                        BubbleCreationCost = BubbleCreationCost,
                        BubbleSustainCost = BubbleSustainCost,
                        BubbleCollapseCost = BubbleCollapseCost,
                        Coupling = Coupling,
                        BleedFraction = BleedFraction,
                    };
                    parentEntity.SetDataBlob(synthetic);
                }
                else
                {
                    synthetic.BubbleCreationCost += BubbleCreationCost;
                    synthetic.BubbleSustainCost += BubbleSustainCost;
                    synthetic.BubbleCollapseCost += BubbleCollapseCost;
                    synthetic.Coupling = Math.Max(synthetic.Coupling, Coupling);
                    if (BleedFraction > 0)
                        synthetic.BleedFraction = synthetic.BleedFraction > 0
                            ? Math.Min(synthetic.BleedFraction, BleedFraction)
                            : BleedFraction;
                }
                return;
            }

            if (!parentEntity.TryGetDataBlob<WarpAbilityDB>(out var ablty))
            {
                ablty = new WarpAbilityDB { EnergyType = EnergyType, FromComponents = true };
                parentEntity.SetDataBlob(ablty);
            }
            else
            {
                ablty.FromComponents = true;
            }
            Recalc(parentEntity);
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (parentEntity.TryGetDataBlob<WarpAbilityDB>(out var ablty))
                ablty.FromComponents = true;
            Recalc(parentEntity, exclude: componentInstance);
        }

        /// <summary>
        /// Recomputes <see cref="WarpAbilityDB"/> from installed, enabled and working <see cref="WarpDriveAtb"/> components.
        /// Working drives scale power by <see cref="ComponentInstance.HealthPercent"/>; disabled or removed drives contribute 0.
        /// Synthetic test datablobs without drive components are left untouched.
        /// </summary>
        public static void Recalc(Entity entity, ComponentInstance? exclude = null)
        {
            if (entity == null || !entity.IsValid)
                return;
            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return;

            bool hasAnyDrive = false;
            string? fallbackEnergyType = null;
            string? workingEnergyType = null;
            double totalPower = 0;
            double creation = 0;
            double sustain = 0;
            double collapse = 0;
            double coupling = 0;
            double bleed = 0;

            if (instances.TryGetComponentsByAttribute<WarpDriveAtb>(out var drives))
            {
                foreach (var drive in drives)
                {
                    if (drive == exclude)
                        continue;
                    hasAnyDrive = true;
                    var atb = drive.Design.GetAttribute<WarpDriveAtb>();
                    if (!string.IsNullOrEmpty(atb.EnergyType))
                        fallbackEnergyType = atb.EnergyType;
                    if (!drive.IsEnabled || !drive.IsWorking)
                        continue;
                    if (!string.IsNullOrEmpty(atb.EnergyType))
                        workingEnergyType ??= atb.EnergyType;
                    totalPower += atb.WarpPower * drive.HealthPercent;
                    creation += atb.BubbleCreationCost;
                    sustain += atb.BubbleSustainCost;
                    collapse += atb.BubbleCollapseCost;
                    // A zero coupling is the free drive. The greater number is the one that climbs.
                    coupling = Math.Max(coupling, atb.Coupling);
                    if (atb.BleedFraction > 0)
                        bleed = bleed > 0 ? Math.Min(bleed, atb.BleedFraction) : atb.BleedFraction;
                }
            }

            bool hasDb = entity.TryGetDataBlob<WarpAbilityDB>(out var db);
            if (!hasAnyDrive && (!hasDb || !db!.FromComponents))
                return;

            if (!hasDb || db == null)
            {
                db = new WarpAbilityDB { FromComponents = true };
                entity.SetDataBlob(db);
            }
            else
            {
                db.FromComponents = true;
            }

            string? energyType = workingEnergyType ?? fallbackEnergyType;
            if (!string.IsNullOrEmpty(energyType))
                db.EnergyType = energyType;

            db.TotalWarpPower = totalPower;
            db.BubbleCreationCost = creation;
            db.BubbleSustainCost = sustain;
            db.BubbleCollapseCost = collapse;
            db.Coupling = coupling;
            db.BleedFraction = bleed;
            if (totalPower <= 0)
                db.MaxSpeed = 0;
        }

        public string AtbName()
        {
            return "Warp Drive";
        }

        public string AtbDescription()
        {

            return " ";
        }
    }
}