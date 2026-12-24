using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Names;
using Pulsar4X.Datablobs;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Storage
{
    /// <summary>
    /// Contains info on how an entitiy can be stored.
    /// NOTE an entity with this datablob must also have a MassVolumeDB
    /// </summary>
    public class CargoAbleTypeDB : BaseDataBlob , ICargoable, IComponentDesignAttribute
    {
        public int ID { get; private set; } = Game.GetEntityID();

        public string CargoTypeID { get; internal set; }

        /// <summary>
        /// NOTE! this is an entites *Design* ID, not the EntitesID.
        /// </summary>
        [JsonIgnore]
        public string UniqueID {
            get
            {
                if (OwningEntity.HasDataBlob<DesignInfoDB>())
                {
                    if (!this.OwningEntity.TryGetDataBlob<DesignInfoDB>(out var designInfoDB)) throw new KeyNotFoundException(nameof(DesignInfoDB));
                    return designInfoDB.DesignEntity.Id.ToString();
                }
                else
                    return this.OwningEntity.Id.ToString();
            }
        }

        [JsonIgnore]
        public long MassPerUnit => (long)Math.Ceiling((OwningEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassDry);

        [JsonIgnore]
        public double VolumePerUnit => (OwningEntity.TryGetDataBlob<MassVolumeDB>(out var owningEntityMassVolumeDB) ? owningEntityMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).Volume_m3;

        [JsonIgnore]
        public double Density => (OwningEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).DensityDry_kgm;

        private static string UNKNOWN = "Unknown Object";
        /// <summary>
        /// This should be set to true if the item has become damaged or in any other way needs to maintain state
        /// </summary>
        [JsonIgnore]
        public string Name
        {

            get
            {
                if(OwningEntity == null) return UNKNOWN;
                if(OwningEntity.TryGetDataBlob<NameDB>(out var nameDB))
                {
                    return nameDB.GetName(OwningEntity.FactionOwnerID);
                }
                return UNKNOWN;
            }
        }

        public CargoAbleTypeDB()
        {
        }

        [JsonProperty]
        internal bool MustBeSpecificCargo { get; set; } = false;

        public CargoAbleTypeDB(string cargoTypeID)
        {
            CargoTypeID = cargoTypeID;
        }

        public CargoAbleTypeDB(CargoAbleTypeDB cargoTypeDB)
        {
            ID = cargoTypeDB.ID;
            CargoTypeID = cargoTypeDB.CargoTypeID;
            MustBeSpecificCargo = cargoTypeDB.MustBeSpecificCargo;
        }

        public override object Clone()
        {
            return new CargoAbleTypeDB(this);
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.HasDataBlob<CargoAbleTypeDB>())
                parentEntity.SetDataBlob(new CargoAbleTypeDB(this)); //basicaly just clone the design to the instance.
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
        }

        public string AtbName()
        {
            return "Cargoable";
        }

        public string AtbDescription()
        {
            // FIXME:
            //return "Parent can be stored in " + StaticRefLib.StaticData.CargoTypes[CargoTypeID].Name + " cargo";
            return "";
        }
    }
}