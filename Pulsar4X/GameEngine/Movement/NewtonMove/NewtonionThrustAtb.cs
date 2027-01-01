using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Datablobs;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Components;

namespace Pulsar4X.Movement
{
    public class NewtonionThrustAtb : IComponentDesignAttribute
    {

        //public double SpecificImpulseASL; //maybe future do stuff with planet to space efficencies.

        /// <summary>
        /// in m/s
        /// </summary>
        public double ExhaustVelocity;
        /// <summary>
        /// this is a specific mineral/refined materal etc, rather than a cargo type
        /// </summary>
        public string FuelType;

        /// <summary>
        /// in kg/s (mass)
        /// </summary>
        public double FuelBurnRate;

        /// <summary>Nameplate electrical draw while thrusting, in kW. 0 when the template omits Power Draw (chemical and NTR engines).</summary>
        public double PowerDraw_kW;

        /// <summary>
        /// False for a solid rocket booster: once lit it cannot be shut off or throttled down, and burns at full thrust until
        /// its propellant is gone (it can still point its thrust). True for every liquid and electric engine.
        /// </summary>
        public bool CanThrottle = true;

        public NewtonionThrustAtb(double exhaustVelocity, string fuelType, double fuelBurnRate)
            : this(exhaustVelocity, fuelType, fuelBurnRate, 0)
        {
        }

        /// <summary>
        /// Json.NET needs one marked constructor when there are several. The parameter name
        /// <paramref name="PowerDraw_kW"/> matches the serialized field. Old saves omit it;
        /// the default 0 is used and does not throw. <see cref="CanThrottle"/> is not a parameter here: Json.NET sets
        /// the field afterwards when the save has it, and an old save without it keeps the initial true.
        /// </summary>
        [JsonConstructor]
        public NewtonionThrustAtb(double exhaustVelocity, string fuelType, double fuelBurnRate, double PowerDraw_kW = 0)
        {
            ExhaustVelocity = exhaustVelocity;
            FuelType = fuelType;
            FuelBurnRate = fuelBurnRate;
            this.PowerDraw_kW = double.IsFinite(PowerDraw_kW) ? Math.Max(0, PowerDraw_kW) : 0;
        }

        /// <summary>
        /// For templates: all five arguments, the last false for a solid booster (the component designer does not fill in
        /// optional arguments).
        /// </summary>
        public NewtonionThrustAtb(double exhaustVelocity, string fuelType, double fuelBurnRate, double PowerDraw_kW, bool canThrottle)
            : this(exhaustVelocity, fuelType, fuelBurnRate, PowerDraw_kW)
        {
            CanThrottle = canThrottle;
        }


        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.TryGetDataBlob<NewtonThrustAbilityDB>(out var db))
            {
                db = new NewtonThrustAbilityDB(FuelType) { FromComponents = true };
                parentEntity.SetDataBlob(db);
            }
            else
            {
                db.FuelType = FuelType;
                db.FromComponents = true;
            }
            Recalc(parentEntity);
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (parentEntity.TryGetDataBlob<NewtonThrustAbilityDB>(out var db))
                db.FromComponents = true;
            Recalc(parentEntity, exclude: componentInstance);
        }

        /// <summary>
        /// Recomputes <see cref="NewtonThrustAbilityDB"/> from installed, enabled and working
        /// (<see cref="ComponentInstance.IsWorking"/>) <see cref="NewtonionThrustAtb"/> components.
        /// Synthetic test datablobs without drive components (and never populated from components) are left untouched.
        /// </summary>
        public static void Recalc(Entity entity, ComponentInstance? exclude = null)
        {
            if (entity == null || !entity.IsValid)
                return;
            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return;

            bool hasAnyDrive = false;
            string? fallbackFuelType = null;
            string? workingFuelType = null;
            double burn = 0;
            double newtons = 0;
            double power = 0;
            bool canThrottle = true;

            if (instances.TryGetComponentsByAttribute<NewtonionThrustAtb>(out var drives))
            {
                foreach (var drive in drives)
                {
                    if (drive == exclude)
                        continue;
                    hasAnyDrive = true;
                    var atb = drive.Design.GetAttribute<NewtonionThrustAtb>();
                    if (!string.IsNullOrEmpty(atb.FuelType))
                        fallbackFuelType = atb.FuelType;
                    if (!drive.IsEnabled || !drive.IsWorking)
                        continue;
                    if (!string.IsNullOrEmpty(atb.FuelType))
                        workingFuelType = atb.FuelType;
                    burn += atb.FuelBurnRate;
                    newtons += atb.ExhaustVelocity * atb.FuelBurnRate;
                    power += atb.PowerDraw_kW;
                    if (!atb.CanThrottle)
                        canThrottle = false;
                }
            }

            bool hasDb = entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var db);
            if (!hasAnyDrive && (!hasDb || !db!.FromComponents))
                return;

            if (!hasDb || db == null)
            {
                db = new NewtonThrustAbilityDB(workingFuelType ?? fallbackFuelType ?? "") { FromComponents = true };
                entity.SetDataBlob(db);
            }
            else
            {
                db.FromComponents = true;
            }

            string? fuelType = workingFuelType ?? fallbackFuelType;
            if (!string.IsNullOrEmpty(fuelType))
                db.FuelType = fuelType;

            db.FuelBurnRate = burn;
            db.ThrustInNewtons = newtons;
            db.PowerDraw_kW = power;
            db.ExhaustVelocity = burn > 0 ? newtons / burn : 0;
            db.CanThrottle = canThrottle;

            // Keep DeltaV in sync with the updated ExhaustVelocity and current propellant/mass.
            if (entity.TryGetDataBlob<MassVolumeDB>(out var mass))
            {
                if (entity.HasDataBlob<Pulsar4X.Storage.CargoStorageDB>()
                    && !string.IsNullOrEmpty(db.FuelType)
                    && entity.Manager?.Game?.Factions != null
                    && entity.Manager.Game.Factions.ContainsKey(entity.FactionOwnerID))
                {
                    Pulsar4X.Storage.CargoTransferProcessor.UpdateMassFuelAndDeltaV(entity);
                }
                else
                {
                    db.SetFuel(db.TotalFuel_kg, mass.MassTotal);
                }
            }
        }

        public string AtbName()
        {
            return "Newton Thrust";
        }

        public string AtbDescription()
        {
            return CanThrottle ? " " : "Solid booster: burns at full thrust until empty once lit.";
        }
    }
}
