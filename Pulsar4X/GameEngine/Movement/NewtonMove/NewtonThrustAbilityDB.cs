using System;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Movement
{
    public class NewtonThrustAbilityDB : BaseDataBlob, IAbilityDescription
    {
        public double ThrustInNewtons = 0;
        //public double SpecificImpulseASL = 0;
        public double ExhaustVelocity = 0;
        public string FuelType; //todo: change this to a list and enable multple fuel types.

        /// <summary>
        /// in Kg/s
        /// </summary>
        public double FuelBurnRate = 0;
        /// <summary>Nameplate electrical draw while thrusting, in kW. 0 when the engines have no Power Draw.</summary>
        public double PowerDraw_kW = 0;
        /// <summary>True once populated from installed <see cref="NewtonionThrustAtb"/> components, so recounting knows to zero it when all drives are lost.</summary>
        [JsonProperty]
        internal bool FromComponents;
        public double TotalFuel_kg { get; private set; }

        /// <summary>
        /// False when a solid booster is fitted (see <see cref="NewtonionThrustAtb.CanThrottle"/>): once
        /// <see cref="Ignited"/> it burns at full thrust until the propellant is gone. True for old saves.
        /// </summary>
        public bool CanThrottle = true;
        /// <summary>A booster that cannot throttle has started its burn.</summary>
        public bool Ignited;
        /// <summary>Unit direction a lit booster thrusts along when nothing steers it.</summary>
        public Vector3 BurnDirection;

        /// <summary>Below this much Δv left a lit booster has burnt out, m/s.</summary>
        public const double BurnoutDeltaV_ms = 1e-3;

        /// <summary>
        /// non fuel mass. will need updating when non fuel cargo is added/removed.
        /// (should be the mass of the ship plus any cargo including fuel not usable by this ship).
        /// </summary>
        //public double DryMass_kg { get; internal set; }

        /// <summary>
        /// Amount of DeltaV the ship has availible.
        /// </summary>
        public double DeltaV { get; private set; } = 0;

        /// <summary>
        /// removes fuel and correct amount of DV.
        /// ***USE CargoTransferProcessor.AddRemoveCargoMass instead of this!***
        /// </summary>
        /// <param name="fuel">in kg</param>
        private void BurnFuel(double fuel, double wetMass_kg)
        {
            TotalFuel_kg -= fuel;
            double dryMass = wetMass_kg - fuel;
            DeltaV = OrbitMath.TsiolkovskyRocketEquation(wetMass_kg, dryMass, ExhaustVelocity);
        }

        /// <summary>
        /// removes deltaV and correct amount of fuel.
        /// does NOT update the ships total mass or remove fuel from CargoStorageDB
        /// ***USE CargoTransferProcessor.AddRemoveCargoMass instead of this!***
        /// </summary>
        /// <param name="dv"></param>
        /// <returns>fuel Burned in kg</returns>
        private double BurnDeltaV(double dv, double WetMass_kg)
        {
            DeltaV -= dv;
            double fuelBurned = OrbitMath.TsiolkovskyFuelUse(WetMass_kg, ExhaustVelocity, dv);
            TotalFuel_kg -= fuelBurned;
            return fuelBurned;
        }

        /// <summary>
        /// Adds fuel, and updates DeltaV.
        /// ***USE CargoTransferProcessor.AddRemoveCargoMass instead of this!***
        /// </summary>
        /// <param name="fuel"></param>
        private void AddFuel(double fuel, double wetMass_kg)
        {
            TotalFuel_kg += fuel;
            double dryMass = wetMass_kg - fuel;
            DeltaV = OrbitMath.TsiolkovskyRocketEquation(wetMass_kg, dryMass, ExhaustVelocity);
        }

        /// <summary>
        /// Sets a given amount of fuel, and updates DeltaV.
        /// ***USE CargoTransferProcessor.AddRemoveCargoMass to add or remove fuel***
        /// </summary>
        /// <param name="fuel">fuel mass</param>
        /// <param name="wetMass_kg">total mass of entity</param>
        internal void SetFuel(double fuel, double wetMass_kg)
        {
            TotalFuel_kg = fuel;
            double dryMass = wetMass_kg - fuel;
            DeltaV = OrbitMath.TsiolkovskyRocketEquation(wetMass_kg, dryMass, ExhaustVelocity);
        }

        /// <summary>
        /// The burn to fly. Unchanged for an engine that can throttle. A booster that cannot is held at full thrust once
        /// lit (it is lit by any burn, or already <see cref="Ignited"/>): along <paramref name="manuverDeltaV"/> when that
        /// steers it, else along <see cref="BurnDirection"/>, with at least all the Δv it has left; zero once burnt out.
        /// </summary>
        public Vector3 HeldBurn(Vector3 manuverDeltaV)
        {
            if (CanThrottle)
                return manuverDeltaV;
            double asked = manuverDeltaV.Length();
            if (!Ignited && asked <= 0)
                return manuverDeltaV;
            if (TotalFuel_kg <= 0 || DeltaV <= BurnoutDeltaV_ms)
                return Vector3.Zero;
            Vector3 direction = asked > 0 ? manuverDeltaV / asked : BurnDirection;
            if (direction.Length() <= 0)
                return manuverDeltaV;
            return direction * Math.Max(asked, DeltaV);
        }

        [JsonConstructor]
        private NewtonThrustAbilityDB()
        {
        }

        public NewtonThrustAbilityDB(string fuelType)
        {
            FuelType = fuelType;
        }

        public NewtonThrustAbilityDB(NewtonThrustAbilityDB db)
        {
            ThrustInNewtons = db.ThrustInNewtons;
            ExhaustVelocity = db.ExhaustVelocity;
            FuelType = db.FuelType;
            FuelBurnRate = db.FuelBurnRate;
            PowerDraw_kW = db.PowerDraw_kW;
            FromComponents = db.FromComponents;
            CanThrottle = db.CanThrottle;
            Ignited = db.Ignited;
            BurnDirection = db.BurnDirection;
            //DryMass_kg = db.DryMass_kg;
            TotalFuel_kg = db.TotalFuel_kg;
            DeltaV = db.DeltaV;
        }

        public override object Clone()
        {
            return new NewtonThrustAbilityDB(this);
        }

        public string AbilityName()
        {
            return "Newtonion Thrust";
        }

        public string AbilityDescription()
        {
            string desc = "";
            desc += "Thrust : " + ThrustInNewtons + " N\n";
            desc += "Δv : " + DeltaV + " m/s\n";
            if (!CanThrottle)
                desc += "Solid booster: burns at full thrust until empty once lit\n";
            return desc;
        }
    }
}