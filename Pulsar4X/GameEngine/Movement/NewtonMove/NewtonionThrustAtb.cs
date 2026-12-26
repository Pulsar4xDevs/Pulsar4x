using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Datablobs;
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
            NewtonThrustAbilityDB db;
            if (!parentEntity.HasDataBlob<NewtonThrustAbilityDB>())
            {
                db = new NewtonThrustAbilityDB(FuelType);
                parentEntity.SetDataBlob(db);
            }
            else
            {
                // Set the fuel type equal to the engine fuel type
                if (!parentEntity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                db = newtonThrustAbilityDB;
                db.FuelType = FuelType;
                // if(db.FuelType != FuelType)
                //     throw new Exception("prime entity can only have thrusters which use the same fuel type");
                //todo: fix so we can use different fuel types on the prime entity.
            }

            //db.ThrustInNewtons += ThrustInNewtons;
            db.ExhaustVelocity = ExhaustVelocity;
            db.FuelBurnRate += FuelBurnRate;
            db.ThrustInNewtons += ExhaustVelocity * FuelBurnRate;
            db.PowerDraw_kW += PowerDraw_kW;
            // One solid booster makes the whole stack burn to empty once lit.
            if (!CanThrottle)
                db.CanThrottle = false;

            /*
            var wetmass = parentEntity.GetDataBlob<MassVolumeDB>().Mass;
            ProcessedMaterialSD foo = StaticRefLib.StaticData.CargoGoods.GetMaterials()[FuelType];
            var cargo = parentEntity.GetDataBlob<CargoStorageDB>();
            var fuelAmount = StorageSpaceProcessor.GetAmount(cargo, foo);
            var dryMass = wetmass - fuelAmount;
            db.DeltaV = OrbitMath.TsiolkovskyRocketEquation(wetmass, dryMass, ExhaustVelocity);
            */
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {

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
